using BuildingBlocks.Tenancy;
using Microsoft.EntityFrameworkCore;
using TaxVision.Catalog.Infrastructure.Persistence;
using TaxVision.Catalog.Infrastructure.Purge;

namespace TaxVision.Catalog.Tests.Purge;

/// <summary>V2-F5-L11: toda entidad con TenantId se purga o se conserva a propósito; una tabla nueva no se olvida.</summary>
public sealed class CatalogTenantPurgeCoverageTests
{
    [Fact]
    public void Every_tenant_entity_is_purged_or_retained()
    {
        using var db = new CatalogDbContext(
            new DbContextOptionsBuilder<CatalogDbContext>().UseSqlServer("Server=model-only").Options,
            new NoTenant()
        );

        var missing = db
            .Model.GetEntityTypes()
            .Where(e => e.FindProperty("TenantId") is not null)
            .Select(e => e.ClrType)
            .Except(CatalogTenantPurgeParticipant.PurgedEntities.Concat(CatalogTenantPurgeParticipant.RetainedEntities))
            .Select(t => t.Name);

        Assert.Empty(missing);
    }

    private sealed class NoTenant : ITenantContext
    {
        public Guid TenantId => Guid.Empty;
        public bool HasTenant => false;

        public void SetTenant(Guid id) { }
    }
}
