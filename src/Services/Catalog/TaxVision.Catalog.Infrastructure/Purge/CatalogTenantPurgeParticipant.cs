using BuildingBlocks.Messaging.TenantIntegrationEvents;
using Microsoft.EntityFrameworkCore;
using TaxVision.Catalog.Domain.Categories;
using TaxVision.Catalog.Domain.Items;
using TaxVision.Catalog.Domain.Permissions;
using TaxVision.Catalog.Domain.RateLimiting;
using TaxVision.Catalog.Infrastructure.Persistence;

namespace TaxVision.Catalog.Infrastructure.Purge;

/// <summary>V2-F5-L11: borra todo lo de la oficina en la base de Catalog (sin excepciones legales).</summary>
public sealed class CatalogTenantPurgeParticipant(CatalogDbContext db) : ITenantPurgeParticipant
{
    /// <summary>Entidades que se borran (los atributos no llevan TenantId: se borran por su ítem).</summary>
    public static IReadOnlyList<Type> PurgedEntities { get; } =
    [
        typeof(CatalogItemAttribute),
        typeof(CatalogItem),
        typeof(Category),
        typeof(UserPermissionsProjection),
        typeof(RolePermissionsProjection),
        typeof(TenantPlanCodeProjection),
    ];

    /// <summary>Entidades con TenantId que se conservan.</summary>
    public static IReadOnlyList<Type> RetainedEntities { get; } = [];

    public string Service => "Catalog";

    public async Task<TenantPurgeOutcome> PurgeAsync(Guid tenantId, CancellationToken ct)
    {
        var items = db.CatalogItems.IgnoreQueryFilters().Where(i => i.TenantId == tenantId);
        var categories = db.Categories.IgnoreQueryFilters().Where(c => c.TenantId == tenantId);

        long deleted = 0;
        deleted += await db
            .CatalogItemAttributes.Where(a => items.Select(i => i.Id).Contains(a.CatalogItemId))
            .ExecuteDeleteAsync(ct);
        deleted += await items.ExecuteDeleteAsync(ct);

        // El árbol tiene FK a sí mismo sin cascada: se sueltan los padres antes de borrar.
        await categories
            .Where(c => c.ParentCategoryId != null)
            .ExecuteUpdateAsync(s => s.SetProperty(c => c.ParentCategoryId, (Guid?)null), ct);
        deleted += await categories.ExecuteDeleteAsync(ct);

        deleted += await db
            .UserPermissionsProjections.IgnoreQueryFilters()
            .Where(p => p.TenantId == tenantId)
            .ExecuteDeleteAsync(ct);
        deleted += await db
            .RolePermissionsProjections.IgnoreQueryFilters()
            .Where(p => p.TenantId == tenantId)
            .ExecuteDeleteAsync(ct);
        deleted += await db
            .TenantPlanCodeProjections.IgnoreQueryFilters()
            .Where(p => p.TenantId == tenantId)
            .ExecuteDeleteAsync(ct);

        return new TenantPurgeOutcome(deleted);
    }
}
