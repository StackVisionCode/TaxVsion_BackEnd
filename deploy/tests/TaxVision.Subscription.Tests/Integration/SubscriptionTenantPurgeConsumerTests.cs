extern alias BbTesting;

using BbTesting::TaxVision.BuildingBlocks.Testing.Integration;
using BuildingBlocks.Messaging.TenantIntegrationEvents;
using BuildingBlocks.Tenancy;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging.Abstractions;
using TaxVision.Subscription.Application.Purge;
using TaxVision.Subscription.Infrastructure.Persistence;
using TaxVision.Subscription.Infrastructure.Purge;
using Xunit;

namespace TaxVision.Subscription.Tests.Integration;

/// <summary>
/// V2-F5-L11: la purga borra la suscripción de la oficina y lo que cuelga de ella, y deja intacta a la otra. El
/// mandato de cobro recurrente (<c>TenantPaymentMandates</c>, con su preferencia padre) queda: candidata a excepción
/// legal; decide el dueño.
/// </summary>
public sealed class SubscriptionTenantPurgeConsumerTests : IAsyncLifetime
{
    private static readonly Guid Target = Guid.NewGuid();
    private static readonly Guid Other = Guid.NewGuid();
    private static readonly IReadOnlySet<string> Kept = new HashSet<string>
    {
        "TenantBillingPreferences",
        "TenantPaymentMandates",
    };
    private MigrationTestDatabase _database = null!;

    public async Task InitializeAsync()
    {
        _database = new MigrationTestDatabase(ServerConnectionString, "subpurge");
        await using var db = NewContext();
        await db.Database.MigrateAsync();
    }

    public async Task DisposeAsync() => await _database.DisposeAsync();

    [Fact]
    public async Task Deletes_only_the_target_tenant()
    {
        var rows = await SeedAsync();
        var run = Guid.NewGuid();

        var ack = await PurgeAsync(run, attempt: 1);

        Assert.NotNull(ack);
        Assert.Equal("Subscription", ack.Service);
        Assert.Equal(Target, ack.PurgedTenantId);
        Assert.Equal(run, ack.PurgeRunId);
        Assert.Equal([TenantPurgeLegalExceptions.LegalRecords], ack.RetainedLegalExceptions);
        Assert.Equal(0, ack.DeletedFiles);
        var targetRows = rows.Where(r => r.TenantId == Target).ToList();
        Assert.Equal(targetRows.Count(r => !Kept.Contains(r.Table)), ack.DeletedRecords);
        Assert.Empty(await TenantRowsSeeder.PurgeProblemsAsync(_database.ConnectionString, rows, Target, Kept));
        await using var db = NewContext();
        // Incluye las tablas propias de sus colecciones owned (caen en cascada con el dueño).
        var purgedTables = db
            .Model.GetEntityTypes()
            .Where(e => SubscriptionTenantPurge.PurgedEntities.Contains(OwnerOf(e).ClrType))
            .Select(e => e.GetTableName()!)
            .ToHashSet();
        Assert.Equal(
            purgedTables.Order(),
            targetRows.Select(r => r.Table).Where(t => !Kept.Contains(t)).Distinct().Order()
        );
    }

    // Candidata a excepción legal (consentimiento de cobro recurrente); decide el dueño.
    [Fact]
    public async Task Payment_mandates_are_kept()
    {
        var rows = await SeedAsync();

        await PurgeAsync(Guid.NewGuid(), attempt: 1);

        foreach (var table in Kept)
        {
            var row = Assert.Single(rows, r => r.Table == table && r.TenantId == Target);
            Assert.True(await TenantRowsSeeder.ExistsAsync(_database.ConnectionString, row), table);
        }
    }

    [Fact]
    public async Task Second_request_is_harmless()
    {
        var rows = await SeedAsync();
        var run = Guid.NewGuid();

        var first = await PurgeAsync(run, attempt: 1);
        var second = await PurgeAsync(run, attempt: 2);

        Assert.True(first!.DeletedRecords > 0);
        Assert.NotNull(second);
        Assert.Equal(run, second.PurgeRunId);
        Assert.Equal(0, second.DeletedRecords);
        Assert.Empty(await TenantRowsSeeder.PurgeProblemsAsync(_database.ConnectionString, rows, Target, Kept));
    }

    private static string ServerConnectionString =>
        Environment.GetEnvironmentVariable("SUBSCRIPTION_DB_CONNECTION")
        ?? new ConfigurationBuilder()
            .AddUserSecrets("e4b1c9d2-7f3a-4a86-9b2d-subscription1")
            .Build()
            .GetConnectionString("Default")
        ?? throw new InvalidOperationException("Set SUBSCRIPTION_DB_CONNECTION or the Api user-secrets.");

    private SubscriptionDbContext NewContext() =>
        new(
            new DbContextOptionsBuilder<SubscriptionDbContext>().UseSqlServer(_database.ConnectionString).Options,
            new NoTenant()
        );

    private static IEntityType OwnerOf(IEntityType entity) =>
        entity.IsOwned() ? OwnerOf(entity.FindOwnership()!.PrincipalEntityType) : entity;

    private Task<IReadOnlyList<SeededRow>> SeedAsync() =>
        TenantRowsSeeder.SeedAsync(_database.ConnectionString, [Target, Other]);

    private async Task<TenantPurgeStepCompletedIntegrationEvent?> PurgeAsync(Guid run, int attempt)
    {
        await using var db = NewContext();
        var request = new TenantPurgeRequestedIntegrationEvent
        {
            TenantId = Target,
            PurgedTenantId = Target,
            PurgeRunId = run,
            Attempt = attempt,
            ClosedAtUtc = DateTime.UtcNow.AddDays(-400),
            RequestedAtUtc = DateTime.UtcNow,
        };
        return await TenantPurgeRequestedConsumer.Handle(
            request,
            new SubscriptionTenantPurge(db),
            db,
            TimeProvider.System,
            NullLogger<TenantPurgeRequestedIntegrationEvent>.Instance,
            CancellationToken.None
        );
    }

    private sealed class NoTenant : ITenantContext
    {
        public Guid TenantId => Guid.Empty;
        public bool HasTenant => false;

        public void SetTenant(Guid tenantId) { }
    }
}
