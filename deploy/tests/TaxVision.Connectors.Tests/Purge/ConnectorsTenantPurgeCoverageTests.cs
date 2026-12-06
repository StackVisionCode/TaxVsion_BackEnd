using BuildingBlocks.Tenancy;
using Microsoft.EntityFrameworkCore;
using TaxVision.Connectors.Infrastructure.Persistence;
using TaxVision.Connectors.Infrastructure.Purge;

namespace TaxVision.Connectors.Tests.Purge;

/// <summary>
/// V2-F5-L11: toda entidad con TenantId, o que cuelga de un buzón por AccountId, se purga o se conserva a propósito;
/// una tabla nueva no se olvida.
/// </summary>
public sealed class ConnectorsTenantPurgeCoverageTests
{
    [Fact]
    public void Every_tenant_entity_is_purged_or_retained()
    {
        using var db = new ConnectorsDbContext(
            new DbContextOptionsBuilder<ConnectorsDbContext>().UseSqlServer("Server=model-only").Options,
            new NoTenant()
        );

        var missing = db
            .Model.GetEntityTypes()
            .Where(e => e.FindProperty("TenantId") is not null || e.FindProperty("AccountId") is not null)
            .Select(e => e.ClrType)
            .Except(
                ConnectorsTenantPurgeParticipant.PurgedEntities.Concat(
                    ConnectorsTenantPurgeParticipant.RetainedEntities
                )
            )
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
