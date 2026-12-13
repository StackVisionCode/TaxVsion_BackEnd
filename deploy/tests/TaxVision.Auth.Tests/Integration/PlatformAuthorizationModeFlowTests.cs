using System.Text.Json;
using BuildingBlocks.Messaging.AuthIntegrationEvents;
using BuildingBlocks.Messaging.PlatformIntegrationEvents;
using BuildingBlocks.Tenancy;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Options;
using StackExchange.Redis;
using TaxVision.Auth.Application.Abstractions;
using TaxVision.Auth.Application.Common;
using TaxVision.Auth.Application.Platform.AuthorizationMode;
using TaxVision.Auth.Domain.Platform;
using TaxVision.Auth.Infrastructure.Persistence;
using TaxVision.Auth.Infrastructure.Persistence.Repositories;
using TaxVision.Auth.Infrastructure.Security;
using TaxVision.Auth.Tests.Application;

namespace TaxVision.Auth.Tests.Integration;

/// <summary>
/// V2-F1-L13 contra SQL Server y Redis locales: guardar → publicar → el consumidor escribe Redis solo si la versión es
/// mayor. Usa una clave Redis propia y deja la fila de la política como la encontró.
/// </summary>
[Collection(PlatformOperatorsCollection.Name)]
public sealed class PlatformAuthorizationModeFlowTests : IAsyncLifetime
{
    private const string Reason = "Measure the platform bypass in local";
    private readonly Guid _actor = Guid.NewGuid();
    private readonly string _key = $"test:authz:platform-mode:{Guid.NewGuid():N}";
    private ConnectionMultiplexer _redis = null!;
    private RedisPlatformAuthorizationModeStore _store = null!;
    private Original? _original;

    private sealed record Original(PlatformAuthorizationMode GlobalMode, string ServiceModesJson, long Version);

    private static string RedisConnectionString =>
        new ConfigurationBuilder()
            .AddUserSecrets("c9f518b8-3374-4abd-a7b6-f0b20cb0877f")
            .Build()
            .GetConnectionString("Redis")
        ?? "localhost:6379";

    public async Task InitializeAsync()
    {
        _redis = await ConnectionMultiplexer.ConnectAsync(RedisConnectionString);
        _store = new RedisPlatformAuthorizationModeStore(_redis, _key);
        await using var db = NewContext();
        _original = await db
            .PlatformAuthorizationPolicies.AsNoTracking()
            .Where(policy => policy.Id == PlatformAuthorizationPolicy.GlobalId)
            .Select(policy => new Original(policy.GlobalMode, policy.ServiceModesJson, policy.Version))
            .FirstOrDefaultAsync();
    }

    public async Task DisposeAsync()
    {
        await using var db = NewContext();
        await db
            .PlatformAuthorizationPolicyChanges.Where(change => change.ChangedByUserId == _actor)
            .ExecuteDeleteAsync();
        if (_original is not null)
            await db
                .PlatformAuthorizationPolicies.Where(policy => policy.Id == PlatformAuthorizationPolicy.GlobalId)
                .ExecuteUpdateAsync(set =>
                    set.SetProperty(policy => policy.GlobalMode, _original.GlobalMode)
                        .SetProperty(policy => policy.ServiceModesJson, _original.ServiceModesJson)
                        .SetProperty(policy => policy.Version, _original.Version)
                );
        await _redis.GetDatabase().KeyDeleteAsync(_key);
        await _redis.DisposeAsync();
    }

    [Fact]
    public async Task Change_is_saved_published_and_written_to_redis()
    {
        Assert.NotNull(_original);
        var target =
            _original.GlobalMode == PlatformAuthorizationMode.Observe
                ? PlatformAuthorizationMode.Legacy
                : PlatformAuthorizationMode.Observe;
        var bus = new FakeMessageBus();

        await using (var db = NewContext())
        {
            var result = await ChangePlatformAuthorizationModeHandler.Handle(
                new ChangePlatformAuthorizationModeCommand(_actor, target, null, Reason),
                new PlatformAuthorizationPolicyRepository(db),
                new PlatformOwnerGuardTests.FakePlatformOwners([_actor], activeCount: 1),
                new UserRepository(db),
                new FakeRequestContext(),
                new FakeCorrelationContext(),
                Options.Create(new PlatformAuditOptions { Enabled = true }),
                Options.Create(new PlatformAuthorizationModeOptions()),
                db,
                bus,
                CancellationToken.None
            );
            Assert.True(result.IsSuccess, result.IsFailure ? result.Error.Message : null);
        }

        var changed = Assert.Single(bus.Published.OfType<PlatformAuthorizationModeChangedIntegrationEvent>());
        Assert.Equal(_original.Version + 1, changed.Version);
        Assert.Equal(target.ToString(), changed.GlobalMode);
        var audit = Assert.Single(bus.Published.OfType<PlatformOperatorActionRecordedIntegrationEvent>());
        Assert.Equal(PlatformAuthorizationModeHandlers.ChangedAction, audit.Action);

        await using (var db = NewContext())
        {
            var stored = await db
                .PlatformAuthorizationPolicies.AsNoTracking()
                .SingleAsync(policy => policy.Id == PlatformAuthorizationPolicy.GlobalId);
            Assert.Equal(changed.Version, stored.Version);
            Assert.Equal(
                1,
                await db.PlatformAuthorizationPolicyChanges.CountAsync(change => change.ChangedByUserId == _actor)
            );
        }

        await PlatformAuthorizationModeChangedConsumer.Handle(changed, _store, CancellationToken.None);

        var written = JsonDocument.Parse((string)(await _redis.GetDatabase().StringGetAsync(_key))!).RootElement;
        Assert.Equal(changed.Version, written.GetProperty("version").GetInt64());
        Assert.Equal(target.ToString(), written.GetProperty("globalMode").GetString());
    }

    [Fact]
    public async Task Older_version_does_not_overwrite_redis()
    {
        Assert.True(await _store.WriteIfNewerAsync(Snapshot(5, "Observe"), CancellationToken.None));

        Assert.False(await _store.WriteIfNewerAsync(Snapshot(4, "Enforce"), CancellationToken.None));
        Assert.False(await _store.WriteIfNewerAsync(Snapshot(5, "Enforce"), CancellationToken.None));

        var stored = await _store.ReadAsync(CancellationToken.None);
        Assert.Equal(5, stored!.Version);
        Assert.Equal("Observe", stored.GlobalMode);
        Assert.True(await _store.WriteIfNewerAsync(Snapshot(6, "Enforce"), CancellationToken.None));
    }

    private static PlatformAuthorizationModeSnapshot Snapshot(long version, string globalMode) =>
        new(version, globalMode, new Dictionary<string, string> { ["Customer"] = "Legacy" });

    private static AuthDbContext NewContext() =>
        new(
            new DbContextOptionsBuilder<AuthDbContext>().UseSqlServer(AuthIntegrationDatabase.ConnectionString).Options,
            new PlatformTenantContext()
        );

    private sealed class PlatformTenantContext : ITenantContext
    {
        public Guid TenantId => PlatformTenant.Id;
        public bool HasTenant => true;

        public void SetTenant(Guid id) { }
    }
}
