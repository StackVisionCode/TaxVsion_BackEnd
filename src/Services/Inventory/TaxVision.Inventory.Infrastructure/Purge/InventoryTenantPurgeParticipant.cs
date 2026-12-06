using BuildingBlocks.Messaging.TenantIntegrationEvents;
using Microsoft.EntityFrameworkCore;
using TaxVision.Inventory.Domain.Permissions;
using TaxVision.Inventory.Domain.RateLimiting;
using TaxVision.Inventory.Domain.Stock;
using TaxVision.Inventory.Domain.Suppliers;
using TaxVision.Inventory.Infrastructure.Persistence;

namespace TaxVision.Inventory.Infrastructure.Purge;

/// <summary>V2-F5-L11: borra todo lo de la oficina en la base de Inventory (sin excepciones legales).</summary>
public sealed class InventoryTenantPurgeParticipant(InventoryDbContext db) : ITenantPurgeParticipant
{
    /// <summary>Entidades con TenantId que se borran.</summary>
    public static IReadOnlyList<Type> PurgedEntities { get; } =
    [
        typeof(ItemSupplier),
        typeof(Supplier),
        typeof(StockMovement),
        typeof(StockLevel),
        typeof(UserPermissionsProjection),
        typeof(RolePermissionsProjection),
        typeof(TenantPlanCodeProjection),
    ];

    /// <summary>Entidades con TenantId que se conservan.</summary>
    public static IReadOnlyList<Type> RetainedEntities { get; } = [];

    public string Service => "Inventory";

    public async Task<TenantPurgeOutcome> PurgeAsync(Guid tenantId, CancellationToken ct)
    {
        long deleted = 0;
        deleted += await db
            .ItemSuppliers.IgnoreQueryFilters()
            .Where(x => x.TenantId == tenantId)
            .ExecuteDeleteAsync(ct);
        deleted += await db.Suppliers.IgnoreQueryFilters().Where(x => x.TenantId == tenantId).ExecuteDeleteAsync(ct);
        deleted += await db
            .StockMovements.IgnoreQueryFilters()
            .Where(x => x.TenantId == tenantId)
            .ExecuteDeleteAsync(ct);
        deleted += await db.StockLevels.IgnoreQueryFilters().Where(x => x.TenantId == tenantId).ExecuteDeleteAsync(ct);
        deleted += await db
            .UserPermissionsProjections.IgnoreQueryFilters()
            .Where(x => x.TenantId == tenantId)
            .ExecuteDeleteAsync(ct);
        deleted += await db
            .RolePermissionsProjections.IgnoreQueryFilters()
            .Where(x => x.TenantId == tenantId)
            .ExecuteDeleteAsync(ct);
        deleted += await db
            .TenantPlanCodeProjections.IgnoreQueryFilters()
            .Where(x => x.TenantId == tenantId)
            .ExecuteDeleteAsync(ct);

        return new TenantPurgeOutcome(deleted);
    }
}
