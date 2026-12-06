using BuildingBlocks.Tenancy;
using Microsoft.EntityFrameworkCore;
using TaxVision.Notes.Infrastructure.Persistence;
using TaxVision.Notes.Infrastructure.Purge;

namespace TaxVision.Notes.Tests.Purge;

/// <summary>V2-F5-L11: toda entidad con TenantId se purga o se conserva a propósito; una tabla nueva no se olvida.</summary>
public sealed class NotesTenantPurgeCoverageTests
{
    [Fact]
    public void Every_tenant_entity_is_purged_or_retained()
    {
        using var db = new NotesDbContext(
            new DbContextOptionsBuilder<NotesDbContext>().UseSqlServer("Server=model-only").Options,
            new NoTenant()
        );

        var missing = db
            .Model.GetEntityTypes()
            .Where(e => e.FindProperty("TenantId") is not null)
            .Select(e => e.ClrType)
            .Except(NotesTenantPurgeParticipant.PurgedEntities.Concat(NotesTenantPurgeParticipant.RetainedEntities))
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
