using BuildingBlocks.Messaging.TenantIntegrationEvents;
using BuildingBlocks.Tenancy;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using TaxVision.Billing.Application.Purge;
using TaxVision.Billing.Infrastructure.Persistence;
using TaxVision.Billing.Infrastructure.Persistence.Purge;
using TaxVision.Testing.TenantPurge;
using Xunit;

namespace TaxVision.Billing.Tests.Integration;

/// <summary>V2-F5-L11: la purga de una oficina contra SQL Server real (base temporal, BIL-14), con dos oficinas.</summary>
[Collection(BillingTestDatabase.Collection)]
public sealed class BillingTenantPurgeConsumerTests(BillingTestDatabase database) : IAsyncLifetime
{
    private readonly Guid _target = Guid.NewGuid();
    private readonly Guid _other = Guid.NewGuid();
    private readonly List<SeededRow> _seeded = [];

    public Task InitializeAsync() => Task.CompletedTask;

    public async Task DisposeAsync()
    {
        await using var db = NewContext();
        await TenantPurgeTestSeeder.CleanupAsync(db, _seeded);
    }

    [Fact]
    public async Task Deletes_only_the_target_tenant()
    {
        var (target, other) = await SeedBothAsync();

        await using var db = NewContext();
        var ack = await HandleAsync(db, _target, attempt: 1);

        Assert.NotNull(ack);
        Assert.Equal("Billing", ack.Service);
        Assert.Equal(_target, ack.PurgedTenantId);
        Assert.Equal(_target, ack.TenantId);
        Assert.Equal(
            TenantPurgeTestAssertions.PurgeableCount(db, target, BillingTenantPurgeParticipant.RetainedEntities.Keys),
            ack.DeletedRecords
        );
        Assert.Equal(0, ack.DeletedFiles);
        Assert.Equal(new[] { TenantPurgeLegalExceptions.TaxOffixInvoices }, ack.RetainedLegalExceptions);
        await TenantPurgeTestAssertions.TargetPurgedAndOtherIntactAsync(
            db,
            target,
            other,
            BillingTenantPurgeParticipant.RetainedEntities.Keys
        );
    }

    [Fact]
    public async Task Second_request_is_harmless()
    {
        var (target, other) = await SeedBothAsync();

        await using var db = NewContext();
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
            BillingTenantPurgeParticipant.RetainedEntities.Keys
        );
    }

    [Fact]
    public async Task Ignores_the_platform_tenant()
    {
        await using (var seed = NewContext())
            _seeded.AddRange(await TenantPurgeTestSeeder.SeedAsync(seed, PlatformTenant.Id, Money));

        await using var db = NewContext();
        var ack = await HandleAsync(db, PlatformTenant.Id, attempt: 1);

        Assert.Null(ack);
        foreach (var row in _seeded)
            Assert.True(await TenantPurgeTestSeeder.ExistsAsync(db, row), $"{row} was deleted");
    }

    [Fact]
    public async Task Archived_platform_invoices_are_kept_and_reported()
    {
        await SeedBothAsync();

        await using var db = NewContext();
        var ack = await HandleAsync(db, _target, attempt: 1);

        Assert.NotNull(ack);
        Assert.Equal([TenantPurgeLegalExceptions.TaxOffixInvoices], ack.RetainedLegalExceptions);
        Assert.Equal(1, await db.ArchivedPlatformInvoices.IgnoreQueryFilters().CountAsync(i => i.TenantId == _target));
        Assert.Equal(0, await db.Invoices.IgnoreQueryFilters().CountAsync(i => i.TenantId == _target));
    }

    // Los importes se guardan como "centavos|moneda" y alimentan columnas calculadas.
    private static object? Money(string table, string column) =>
        (table, column) is ("Invoices", "Total" or "AmountPaid" or "AmountDue") or ("InvoicePayments", "Amount")
            ? "0|USD"
            : null;

    private BillingDbContext NewContext() =>
        new(
            new DbContextOptionsBuilder<BillingDbContext>().UseSqlServer(database.ConnectionString).Options,
            new NoTenant()
        );

    private sealed class NoTenant : ITenantContext
    {
        public Guid TenantId => Guid.Empty;
        public bool HasTenant => false;

        public void SetTenant(Guid id) { }
    }

    private async Task<(IReadOnlyList<SeededRow> Target, IReadOnlyList<SeededRow> Other)> SeedBothAsync()
    {
        await using var seed = NewContext();
        var target = await TenantPurgeTestSeeder.SeedAsync(seed, _target, Money);
        var other = await TenantPurgeTestSeeder.SeedAsync(seed, _other, Money);
        _seeded.AddRange(target);
        _seeded.AddRange(other);
        return (target, other);
    }

    private static readonly Guid RunId = Guid.NewGuid();

    private static Task<TenantPurgeStepCompletedIntegrationEvent?> HandleAsync(
        BillingDbContext db,
        Guid tenantId,
        int attempt
    ) =>
        BillingTenantPurgeConsumer.Handle(
            new TenantPurgeRequestedIntegrationEvent
            {
                TenantId = tenantId,
                PurgedTenantId = tenantId,
                PurgeRunId = RunId,
                Attempt = attempt,
                ClosedAtUtc = DateTime.UtcNow.AddDays(-400),
                RequestedAtUtc = DateTime.UtcNow,
            },
            new BillingTenantPurgeParticipant(db),
            db,
            NullLogger<BillingTenantPurgeConsumer>.Instance,
            CancellationToken.None
        );
}
