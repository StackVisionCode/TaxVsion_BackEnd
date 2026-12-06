using BuildingBlocks.Messaging.TenantIntegrationEvents;
using BuildingBlocks.Tenancy;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using TaxVision.Testing.TenantPurge;
using TaxVision.Wallet.Application.Purge;
using TaxVision.Wallet.Infrastructure.Persistence;
using TaxVision.Wallet.Infrastructure.Persistence.Purge;

namespace TaxVision.Wallet.Tests.Integration;

/// <summary>V2-F5-L11: la purga de una oficina contra SQL Server real (base temporal), con dos oficinas.</summary>
public sealed class WalletTenantPurgeConsumerTests : IAsyncLifetime
{
    private readonly Guid _target = Guid.NewGuid();
    private readonly Guid _other = Guid.NewGuid();
    private readonly List<SeededRow> _seeded = [];

    public Task InitializeAsync() => Task.CompletedTask;

    public async Task DisposeAsync()
    {
        await using var db = WalletTenantPurgeDatabase.NewContext();
        await TenantPurgeTestSeeder.CleanupAsync(db, _seeded);
    }

    [Fact]
    public async Task Deletes_only_the_target_tenant()
    {
        var (target, other) = await SeedBothAsync();

        await using var db = WalletTenantPurgeDatabase.NewContext();
        var ack = await HandleAsync(db, _target, attempt: 1);

        Assert.NotNull(ack);
        Assert.Equal("Wallet", ack.Service);
        Assert.Equal(_target, ack.PurgedTenantId);
        Assert.Equal(_target, ack.TenantId);
        Assert.Equal(
            TenantPurgeTestAssertions.PurgeableCount(db, target, WalletTenantPurgeParticipant.RetainedEntities.Keys),
            ack.DeletedRecords
        );
        Assert.Equal(0, ack.DeletedFiles);
        Assert.Equal([TenantPurgeLegalExceptions.LegalRecords], ack.RetainedLegalExceptions);
        await TenantPurgeTestAssertions.TargetPurgedAndOtherIntactAsync(
            db,
            target,
            other,
            WalletTenantPurgeParticipant.RetainedEntities.Keys
        );
    }

    [Fact]
    public async Task Second_request_is_harmless()
    {
        var (target, other) = await SeedBothAsync();

        await using var db = WalletTenantPurgeDatabase.NewContext();
        var first = await HandleAsync(db, _target, attempt: 1);
        var second = await HandleAsync(db, _target, attempt: 2);

        Assert.NotNull(first);
        Assert.NotNull(second);
        Assert.Equal(first.PurgeRunId, second.PurgeRunId);
        Assert.Equal(0, second.DeletedRecords);
        Assert.Equal(first.RetainedLegalExceptions, second.RetainedLegalExceptions);
        await TenantPurgeTestAssertions.TargetPurgedAndOtherIntactAsync(
            db,
            target,
            other,
            WalletTenantPurgeParticipant.RetainedEntities.Keys
        );
    }

    [Fact]
    public async Task Ignores_the_platform_tenant()
    {
        await using (var seed = WalletTenantPurgeDatabase.NewContext())
            _seeded.AddRange(await TenantPurgeTestSeeder.SeedAsync(seed, PlatformTenant.Id));

        await using var db = WalletTenantPurgeDatabase.NewContext();
        var ack = await HandleAsync(db, PlatformTenant.Id, attempt: 1);

        Assert.Null(ack);
        foreach (var row in _seeded)
            Assert.True(await TenantPurgeTestSeeder.ExistsAsync(db, row), $"{row} was deleted");
    }

    [Fact]
    public async Task Ledger_entries_are_kept_as_a_legal_exception_candidate()
    {
        await SeedBothAsync();

        await using var db = WalletTenantPurgeDatabase.NewContext();
        await HandleAsync(db, _target, attempt: 1);

        Assert.Equal(1, await db.LedgerEntries.IgnoreQueryFilters().CountAsync(e => e.TenantId == _target));
        Assert.Equal(0, await db.Wallets.IgnoreQueryFilters().CountAsync(w => w.TenantId == _target));
    }

    private async Task<(IReadOnlyList<SeededRow> Target, IReadOnlyList<SeededRow> Other)> SeedBothAsync()
    {
        await using var seed = WalletTenantPurgeDatabase.NewContext();
        var target = await TenantPurgeTestSeeder.SeedAsync(seed, _target);
        var other = await TenantPurgeTestSeeder.SeedAsync(seed, _other);
        _seeded.AddRange(target);
        _seeded.AddRange(other);
        return (target, other);
    }

    private static readonly Guid RunId = Guid.NewGuid();

    private static Task<TenantPurgeStepCompletedIntegrationEvent?> HandleAsync(
        WalletDbContext db,
        Guid tenantId,
        int attempt
    ) =>
        WalletTenantPurgeConsumer.Handle(
            new TenantPurgeRequestedIntegrationEvent
            {
                TenantId = tenantId,
                PurgedTenantId = tenantId,
                PurgeRunId = RunId,
                Attempt = attempt,
                ClosedAtUtc = DateTime.UtcNow.AddDays(-400),
                RequestedAtUtc = DateTime.UtcNow,
            },
            new WalletTenantPurgeParticipant(db),
            db,
            NullLogger<WalletTenantPurgeConsumer>.Instance,
            CancellationToken.None
        );
}
