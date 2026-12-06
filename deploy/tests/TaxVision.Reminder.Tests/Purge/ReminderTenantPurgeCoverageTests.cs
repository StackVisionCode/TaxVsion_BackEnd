using BuildingBlocks.Tenancy;
using Microsoft.EntityFrameworkCore;
using TaxVision.Reminder.Infrastructure.Persistence;
using TaxVision.Reminder.Infrastructure.Purge;

namespace TaxVision.Reminder.Tests.Purge;

/// <summary>V2-F5-L11: toda entidad con TenantId se purga o se conserva a propósito; una tabla nueva no se olvida.</summary>
public sealed class ReminderTenantPurgeCoverageTests
{
    [Fact]
    public void Every_tenant_entity_is_purged_or_retained()
    {
        using var db = new ReminderDbContext(
            new DbContextOptionsBuilder<ReminderDbContext>().UseSqlServer("Server=model-only").Options,
            new NoTenant()
        );

        var tenantEntities = db
            .Model.GetEntityTypes()
            .Where(e => e.FindProperty("TenantId") is not null)
            .Select(e => e.ClrType)
            .ToHashSet();

        var declared = ReminderTenantPurgeParticipant
            .PurgedEntities.Concat(ReminderTenantPurgeParticipant.RetainedEntities)
            .ToHashSet();

        Assert.Empty(tenantEntities.Except(declared).Select(t => t.Name));
        Assert.Empty(declared.Except(tenantEntities).Select(t => t.Name));
    }

    private sealed class NoTenant : ITenantContext
    {
        public Guid TenantId => Guid.Empty;
        public bool HasTenant => false;

        public void SetTenant(Guid id) { }
    }
}
