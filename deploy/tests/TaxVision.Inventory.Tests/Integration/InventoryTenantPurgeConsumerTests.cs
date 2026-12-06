using BuildingBlocks.Messaging.TenantIntegrationEvents;
using BuildingBlocks.Tenancy;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using TaxVision.Inventory.Application.Purge;
using TaxVision.Inventory.Domain.Permissions;
using TaxVision.Inventory.Domain.RateLimiting;
using TaxVision.Inventory.Domain.Stock;
using TaxVision.Inventory.Domain.Suppliers;
using TaxVision.Inventory.Domain.ValueObjects;
using TaxVision.Inventory.Infrastructure.Persistence;
using TaxVision.Inventory.Infrastructure.Purge;
using Wolverine;

namespace TaxVision.Inventory.Tests.Integration;

/// <summary>V2-F5-L11: la purga borra solo la oficina pedida (dos oficinas en la base temporal) y acusa en cada pasada.</summary>
public sealed class InventoryTenantPurgeConsumerTests : IAsyncLifetime
{
    // Por oficina: nivel, movimiento, proveedor, ítem-proveedor y 3 proyecciones.
    private const int RowsPerTenant = 7;

    private readonly Guid _target = Guid.NewGuid();
    private readonly Guid _other = Guid.NewGuid();

    public async Task InitializeAsync()
    {
        await SeedAsync(_target);
        await SeedAsync(_other);
    }

    public async Task DisposeAsync()
    {
        await using var db = NewContext();
        foreach (var tenantId in new[] { _target, _other })
            await new InventoryTenantPurgeParticipant(db).PurgeAsync(tenantId, default);
    }

    [Fact]
    public async Task Deletes_only_the_target_tenant()
    {
        var bus = new TestMessageContext();

        await RunAsync(_target, bus);

        Assert.Equal(0, await CountAsync(_target));
        Assert.Equal(RowsPerTenant, await CountAsync(_other));

        var ack = Assert.Single(Acks(bus));
        Assert.Equal("Inventory", ack.Service);
        Assert.Equal(_target, ack.PurgedTenantId);
        Assert.Equal(RowsPerTenant, ack.DeletedRecords);
        Assert.Equal(0, ack.DeletedFiles);
        Assert.Empty(ack.RetainedLegalExceptions);
    }

    [Fact]
    public async Task Second_request_is_harmless()
    {
        await RunAsync(_target, new TestMessageContext());
        var bus = new TestMessageContext();

        await RunAsync(_target, bus, attempt: 2);

        var ack = Assert.Single(Acks(bus));
        Assert.Equal(0, ack.DeletedRecords);
        Assert.Equal(0, await CountAsync(_target));
        Assert.Equal(RowsPerTenant, await CountAsync(_other));
    }

    [Fact]
    public async Task Platform_tenant_is_never_purged()
    {
        var bus = new TestMessageContext();

        await RunAsync(PlatformTenant.Id, bus);

        Assert.Empty(Acks(bus));
        Assert.Equal(RowsPerTenant, await CountAsync(_target));
    }

    private static async Task RunAsync(Guid tenantId, TestMessageContext bus, int attempt = 1)
    {
        await using var db = NewContext();
        await InventoryTenantPurgeConsumer.Handle(
            new TenantPurgeRequestedIntegrationEvent
            {
                TenantId = tenantId,
                PurgedTenantId = tenantId,
                PurgeRunId = Guid.NewGuid(),
                Attempt = attempt,
                ClosedAtUtc = DateTime.UtcNow.AddDays(-120),
                RequestedAtUtc = DateTime.UtcNow,
            },
            new InventoryTenantPurgeParticipant(db),
            db,
            bus,
            NullLogger<ITenantPurgeParticipant>.Instance,
            CancellationToken.None
        );
    }

    private static IEnumerable<TenantPurgeStepCompletedIntegrationEvent> Acks(TestMessageContext bus) =>
        bus.Published.Select(m => m is Envelope e ? e.Message : m).OfType<TenantPurgeStepCompletedIntegrationEvent>();

    private static async Task SeedAsync(Guid tenantId)
    {
        var nowUtc = DateTime.UtcNow;
        var itemId = Guid.NewGuid();
        var supplier = Supplier.Create(tenantId, Guid.NewGuid(), "Acme", null, null, null, null, null, nowUtc).Value;

        await using var db = NewContext();
        db.StockLevels.Add(StockLevel.Create(tenantId, itemId, 5, 0, 10, 2, nowUtc).Value);
        db.StockMovements.Add(
            new StockMovement(tenantId, itemId, StockMovementType.Purchase, 5, 0, 5, null, null, Guid.NewGuid(), nowUtc)
        );
        db.Suppliers.Add(supplier);
        db.ItemSuppliers.Add(
            ItemSupplier
                .Create(tenantId, itemId, supplier.Id, "SKU-1", Money.Create(3m, "USD").Value, 2, true, nowUtc)
                .Value
        );
        db.UserPermissionsProjections.Add(
            UserPermissionsProjection.Create(tenantId, Guid.NewGuid(), 1, ["inventory.read"], [])
        );
        db.RolePermissionsProjections.Add(
            RolePermissionsProjection.Create(tenantId, Guid.NewGuid(), "Staff", 1, ["inventory.read"])
        );
        db.TenantPlanCodeProjections.Add(TenantPlanCodeProjection.Create(tenantId, "enterprise", 1));
        await db.SaveChangesAsync();
    }

    private static async Task<int> CountAsync(Guid tenantId)
    {
        await using var db = NewContext();
        return await db.StockLevels.IgnoreQueryFilters().CountAsync(r => r.TenantId == tenantId)
            + await db.StockMovements.IgnoreQueryFilters().CountAsync(r => r.TenantId == tenantId)
            + await db.Suppliers.IgnoreQueryFilters().CountAsync(r => r.TenantId == tenantId)
            + await db.ItemSuppliers.IgnoreQueryFilters().CountAsync(r => r.TenantId == tenantId)
            + await db.UserPermissionsProjections.IgnoreQueryFilters().CountAsync(r => r.TenantId == tenantId)
            + await db.RolePermissionsProjections.IgnoreQueryFilters().CountAsync(r => r.TenantId == tenantId)
            + await db.TenantPlanCodeProjections.IgnoreQueryFilters().CountAsync(r => r.TenantId == tenantId);
    }

    private static InventoryDbContext NewContext() =>
        new(
            new DbContextOptionsBuilder<InventoryDbContext>()
                .UseSqlServer(InventoryIntegrationDatabase.ConnectionString)
                .Options,
            new NoTenant()
        );

    private sealed class NoTenant : ITenantContext
    {
        public Guid TenantId => Guid.Empty;
        public bool HasTenant => false;

        public void SetTenant(Guid id) { }
    }
}
