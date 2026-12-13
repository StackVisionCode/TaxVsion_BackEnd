using BuildingBlocks.CustomerVisibility;
using BuildingBlocks.Messaging.CustomerIntegrationEvents;
using BuildingBlocks.Tenancy;
using BuildingBlocks.Web.Common;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using TaxVision.FinancialInsights.Application.Purge;
using TaxVision.FinancialInsights.Domain.Imports;
using TaxVision.FinancialInsights.Domain.Projections;
using TaxVision.FinancialInsights.Infrastructure.Persistence;
using TaxVision.FinancialInsights.Infrastructure.Persistence.Purge;

namespace TaxVision.FinancialInsights.Tests.Integration;

/// <summary>
/// PB-07 contra SQL real: "Delete client" borra los estados de cuenta del cliente y todo lo extraído de ellos; lo de
/// otro cliente queda. Oficina propia de la prueba.
/// </summary>
public sealed class FinancialInsightsCustomerErasureConsumerTests : IAsyncLifetime
{
    private readonly Guid _tenant = Guid.NewGuid();
    private readonly Guid _customer = Guid.NewGuid();
    private readonly Guid _other = Guid.NewGuid();
    private readonly Guid _erasureId = Guid.NewGuid();
    private readonly Dictionary<Guid, Guid> _documentOf = [];

    public async Task InitializeAsync()
    {
        await using var db = FinancialInsightsIntegrationDatabase.NewContext();
        foreach (var customer in new[] { _customer, _other })
        {
            var batch = ImportBatch.Create(_tenant, customer, Guid.NewGuid(), [Guid.NewGuid()]).Value;
            db.ImportBatches.Add(batch);
            _documentOf[customer] = batch.Documents[0].Id;
            db.AiProcessingReservations.Add(
                AiProcessingReservation.Create(_tenant, batch.Documents[0].Id, "gpt-test", DateTime.UtcNow).Value
            );
            db.MovementExportRecords.Add(
                MovementExportRecord.Record(
                    _tenant,
                    customer,
                    Guid.NewGuid(),
                    12,
                    new DateOnly(2026, 1, 1),
                    new DateOnly(2026, 1, 31),
                    DateTime.UtcNow
                )
            );
            var movement = FinancialMovement
                .Create(
                    _tenant,
                    customer,
                    batch.Documents[0].Id,
                    new DateOnly(2026, 1, 15),
                    "Payroll ACME",
                    1500m,
                    "USD",
                    "credit",
                    "Income",
                    1
                )
                .Value;
            movement.Correct(new MovementCorrection(Description: "Payroll"), 0, Guid.NewGuid(), DateTime.UtcNow);
            db.FinancialMovements.Add(movement);
            db.CustomerDirectoryProjections.Add(
                CustomerDirectoryProjection.Create(_tenant, customer, "Jane Doe", DateTime.UtcNow)
            );
            db.Set<CustomerAssignmentProjection>()
                .Add(CustomerAssignmentProjection.Create(_tenant, customer, Guid.NewGuid(), DateTime.UtcNow));
        }
        await db.SaveChangesAsync();
    }

    public async Task DisposeAsync()
    {
        await using var db = FinancialInsightsIntegrationDatabase.NewContext();
        await new FinancialInsightsTenantPurgeParticipant(db).PurgeAsync(_tenant, default);
    }

    [Fact]
    public async Task Deletes_statements_and_everything_extracted_from_them()
    {
        var ack = await RunAsync(attempt: 1);

        Assert.NotNull(ack);
        Assert.Equal("FinancialInsights", ack.Service);
        Assert.Equal(_erasureId, ack.ErasureId);
        // Lote + documento + movimiento + 2 cambios + directorio + asignación.
        Assert.Equal(7, ack.DeletedRecords);

        await using var db = FinancialInsightsIntegrationDatabase.NewContext();
        Assert.Equal(0, await CountAsync(db, _customer));
        Assert.Equal(7, await CountAsync(db, _other));
    }

    [Fact]
    public async Task Ai_usage_and_download_trail_stay_but_no_longer_point_to_the_customer()
    {
        var ack = await RunAsync(attempt: 1);

        Assert.NotNull(ack);
        Assert.Equal(2, ack.AnonymizedRecords);
        await using var db = FinancialInsightsIntegrationDatabase.NewContext();
        var reservations = await db
            .AiProcessingReservations.IgnoreQueryFilters()
            .Where(r => r.TenantId == _tenant)
            .ToListAsync();
        Assert.Equal(2, reservations.Count);
        Assert.DoesNotContain(reservations, r => r.ImportDocumentId == _documentOf[_customer]);
        Assert.Contains(reservations, r => r.ImportDocumentId == _documentOf[_other]);
        var exports = await db
            .MovementExportRecords.IgnoreQueryFilters()
            .Where(e => e.TenantId == _tenant)
            .ToListAsync();
        Assert.Equal(2, exports.Count);
        Assert.DoesNotContain(exports, e => e.CustomerId == _customer);
        Assert.Single(exports, e => e.CustomerId == Guid.Empty && e.FromDate == null && e.RowCount == 12);
        Assert.Single(exports, e => e.CustomerId == _other && e.FromDate != null);
    }

    [Fact]
    public async Task A_late_assignment_snapshot_does_not_bring_the_client_back()
    {
        await RunAsync(attempt: 1);

        await using (var db = FinancialInsightsIntegrationDatabase.NewContext())
            await CustomerAssignmentsProjectionConsumer.Handle(
                new CustomerAssignmentsChangedIntegrationEvent
                {
                    TenantId = _tenant,
                    CustomerId = _customer,
                    AssigneeUserIds = [Guid.NewGuid()],
                    Version = DateTime.UtcNow.AddDays(1),
                },
                new CustomerAssignmentProjectionStore(db),
                db,
                new CorrelationContext(),
                CancellationToken.None
            );

        await using var check = FinancialInsightsIntegrationDatabase.NewContext();
        Assert.False(
            await check
                .Set<CustomerAssignmentProjection>()
                .IgnoreQueryFilters()
                .AnyAsync(a => a.TenantId == _tenant && a.CustomerId == _customer && a.UserId != Guid.Empty)
        );
    }

    [Fact]
    public async Task Second_request_is_harmless()
    {
        await RunAsync(attempt: 1);

        var retry = await RunAsync(attempt: 2);

        Assert.NotNull(retry);
        Assert.Equal(0, retry.DeletedRecords);
        Assert.Equal(0, retry.AnonymizedRecords);
    }

    [Fact]
    public async Task Platform_tenant_is_ignored()
    {
        await using var db = FinancialInsightsIntegrationDatabase.NewContext();
        var ack = await FinancialInsightsCustomerErasureConsumer.Handle(
            Request(PlatformTenant.Id, 1),
            new FinancialInsightsCustomerErasureParticipant(db),
            db,
            NullLogger<FinancialInsightsCustomerErasureConsumer>.Instance,
            CancellationToken.None
        );

        Assert.Null(ack);
    }

    private async Task<int> CountAsync(FinancialInsightsDbContext db, Guid customer)
    {
        var batches = db
            .ImportBatches.IgnoreQueryFilters()
            .Where(b => b.TenantId == _tenant && b.CustomerId == customer);
        var movements = db
            .FinancialMovements.IgnoreQueryFilters()
            .Where(m => m.TenantId == _tenant && m.CustomerId == customer);
        return await batches.CountAsync()
            + await db.ImportDocuments.IgnoreQueryFilters().CountAsync(d => batches.Any(b => b.Id == d.BatchId))
            + await movements.CountAsync()
            + await db
                .FinancialMovementChanges.IgnoreQueryFilters()
                .CountAsync(c => movements.Any(m => m.Id == c.MovementId))
            + await db
                .CustomerDirectoryProjections.IgnoreQueryFilters()
                .CountAsync(p => p.TenantId == _tenant && p.CustomerId == customer)
            + await db.Set<CustomerAssignmentProjection>()
                .IgnoreQueryFilters()
                .CountAsync(p => p.TenantId == _tenant && p.CustomerId == customer && p.UserId != Guid.Empty);
    }

    private async Task<CustomerErasureStepCompletedIntegrationEvent?> RunAsync(int attempt)
    {
        await using var db = FinancialInsightsIntegrationDatabase.NewContext();
        return await FinancialInsightsCustomerErasureConsumer.Handle(
            Request(_tenant, attempt),
            new FinancialInsightsCustomerErasureParticipant(db),
            db,
            NullLogger<FinancialInsightsCustomerErasureConsumer>.Instance,
            CancellationToken.None
        );
    }

    private CustomerErasureRequestedIntegrationEvent Request(Guid tenantId, int attempt) =>
        new()
        {
            TenantId = tenantId,
            CustomerId = _customer,
            ErasureId = _erasureId,
            RequestedByUserId = Guid.NewGuid(),
            RequestedAtUtc = DateTime.UtcNow,
            Attempt = attempt,
        };
}
