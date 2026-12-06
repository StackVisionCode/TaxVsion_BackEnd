using BuildingBlocks.Messaging.TenantIntegrationEvents;
using BuildingBlocks.Tenancy;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using TaxVision.PaymentApp.Application.Purge;
using TaxVision.PaymentApp.Domain.Tenants;
using TaxVision.PaymentApp.Infrastructure.Persistence;
using TaxVision.PaymentApp.Infrastructure.Persistence.Purge;
using TaxVision.Testing.TenantPurge;

namespace TaxVision.PaymentApp.Tests.Integration;

/// <summary>V2-F5-L11: la purga de una oficina contra SQL Server real (base temporal), con dos oficinas.</summary>
public sealed class PaymentAppTenantPurgeConsumerTests : IAsyncLifetime
{
    private readonly Guid _target = Guid.NewGuid();
    private readonly Guid _other = Guid.NewGuid();
    private readonly List<SeededRow> _seeded = [];

    public Task InitializeAsync() => Task.CompletedTask;

    public async Task DisposeAsync()
    {
        await using var db = PaymentAppTenantPurgeDatabase.NewContext();
        await TenantPurgeTestSeeder.CleanupAsync(db, _seeded);
    }

    [Fact]
    public async Task Deletes_only_the_target_tenant()
    {
        var (target, other) = await SeedBothAsync();

        await using var db = PaymentAppTenantPurgeDatabase.NewContext();
        var ack = await HandleAsync(db, _target, attempt: 1);

        Assert.NotNull(ack);
        Assert.Equal("PaymentApp", ack.Service);
        Assert.Equal(_target, ack.PurgedTenantId);
        Assert.Equal(_target, ack.TenantId);
        Assert.Equal(
            TenantPurgeTestAssertions.PurgeableCount(
                db,
                target,
                PaymentAppTenantPurgeParticipant.RetainedEntities.Keys
            ),
            ack.DeletedRecords
        );
        Assert.Equal(0, ack.DeletedFiles);
        Assert.Equal(new[] { TenantPurgeLegalExceptions.TaxOffixInvoices }, ack.RetainedLegalExceptions);
        await TenantPurgeTestAssertions.TargetPurgedAndOtherIntactAsync(
            db,
            target,
            other,
            PaymentAppTenantPurgeParticipant.RetainedEntities.Keys
        );
    }

    [Fact]
    public async Task Second_request_is_harmless()
    {
        var (target, other) = await SeedBothAsync();

        await using var db = PaymentAppTenantPurgeDatabase.NewContext();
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
            PaymentAppTenantPurgeParticipant.RetainedEntities.Keys
        );
    }

    [Fact]
    public async Task Ignores_the_platform_tenant()
    {
        await using (var seed = PaymentAppTenantPurgeDatabase.NewContext())
            _seeded.AddRange(await TenantPurgeTestSeeder.SeedAsync(seed, PlatformTenant.Id));

        await using var db = PaymentAppTenantPurgeDatabase.NewContext();
        var ack = await HandleAsync(db, PlatformTenant.Id, attempt: 1);

        Assert.Null(ack);
        foreach (var row in _seeded)
            Assert.True(await TenantPurgeTestSeeder.ExistsAsync(db, row), $"{row} was deleted");
    }

    [Fact]
    public async Task Keeps_the_invoices_and_deletes_the_office_projection_and_saved_methods()
    {
        var (target, _) = await SeedBothAsync();
        await using (var seed = PaymentAppTenantPurgeDatabase.NewContext())
        {
            seed.Tenants.Add(
                Tenant
                    .Register(
                        _target,
                        "Target",
                        "t" + _target.ToString("N")[..12],
                        TenantKind.Customer,
                        "America/New_York",
                        DateTime.UtcNow
                    )
                    .Value
            );
            seed.Tenants.Add(
                Tenant
                    .Register(
                        _other,
                        "Other",
                        "o" + _other.ToString("N")[..12],
                        TenantKind.Customer,
                        "America/New_York",
                        DateTime.UtcNow
                    )
                    .Value
            );
            await seed.SaveChangesAsync();
        }

        await using var db = PaymentAppTenantPurgeDatabase.NewContext();
        var ack = await HandleAsync(db, _target, attempt: 1);

        Assert.NotNull(ack);
        Assert.Equal(
            TenantPurgeTestAssertions.PurgeableCount(db, target, PaymentAppTenantPurgeParticipant.RetainedEntities.Keys)
                + 1,
            ack.DeletedRecords
        );
        Assert.False(await db.Tenants.IgnoreQueryFilters().AnyAsync(t => t.Id == _target));
        Assert.True(await db.Tenants.IgnoreQueryFilters().AnyAsync(t => t.Id == _other));
        Assert.Equal(1, await db.SaaSPayments.IgnoreQueryFilters().CountAsync(p => p.TenantId == _target));
        Assert.Equal(1, await db.AuditEntries.IgnoreQueryFilters().CountAsync(a => a.TenantId == _target));
        Assert.Equal(0, await db.TenantProviderCustomers.IgnoreQueryFilters().CountAsync(c => c.TenantId == _target));
        await db.Tenants.IgnoreQueryFilters().Where(t => t.Id == _other).ExecuteDeleteAsync();
    }

    private async Task<(IReadOnlyList<SeededRow> Target, IReadOnlyList<SeededRow> Other)> SeedBothAsync()
    {
        await using var seed = PaymentAppTenantPurgeDatabase.NewContext();
        var target = await TenantPurgeTestSeeder.SeedAsync(seed, _target);
        var other = await TenantPurgeTestSeeder.SeedAsync(seed, _other);
        _seeded.AddRange(target);
        _seeded.AddRange(other);
        return (target, other);
    }

    private static readonly Guid RunId = Guid.NewGuid();

    private static Task<TenantPurgeStepCompletedIntegrationEvent?> HandleAsync(
        PaymentAppDbContext db,
        Guid tenantId,
        int attempt
    ) =>
        PaymentAppTenantPurgeConsumer.Handle(
            new TenantPurgeRequestedIntegrationEvent
            {
                TenantId = tenantId,
                PurgedTenantId = tenantId,
                PurgeRunId = RunId,
                Attempt = attempt,
                ClosedAtUtc = DateTime.UtcNow.AddDays(-400),
                RequestedAtUtc = DateTime.UtcNow,
            },
            new PaymentAppTenantPurgeParticipant(db),
            db,
            NullLogger<PaymentAppTenantPurgeConsumer>.Instance,
            CancellationToken.None
        );
}
