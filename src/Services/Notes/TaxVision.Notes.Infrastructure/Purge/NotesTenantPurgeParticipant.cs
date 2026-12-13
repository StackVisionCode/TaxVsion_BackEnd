using BuildingBlocks.CustomerVisibility;
using BuildingBlocks.Messaging.TenantIntegrationEvents;
using Microsoft.EntityFrameworkCore;
using TaxVision.Notes.Domain.Backfill;
using TaxVision.Notes.Domain.Notes;
using TaxVision.Notes.Domain.Permissions;
using TaxVision.Notes.Domain.Projections;
using TaxVision.Notes.Domain.RateLimiting;
using TaxVision.Notes.Infrastructure.Persistence;

namespace TaxVision.Notes.Infrastructure.Purge;

/// <summary>
/// V2-F5-L11: borra todo lo de la oficina en la base de Notes (sin excepciones legales). Los binarios de los adjuntos
/// los purga CloudStorage; aquí solo se borran las filas con su <c>CloudStorageFileId</c>.
/// </summary>
public sealed class NotesTenantPurgeParticipant(NotesDbContext db) : ITenantPurgeParticipant
{
    /// <summary>Entidades que se borran (los adjuntos no llevan TenantId: se borran por su nota).</summary>
    public static IReadOnlyList<Type> PurgedEntities { get; } =
    [
        typeof(NoteAttachment),
        typeof(NoteRevision),
        typeof(Note),
        typeof(UserPermissionsProjection),
        typeof(RolePermissionsProjection),
        typeof(TenantPlanCodeProjection),
        typeof(CustomerDirectoryEntry),
        typeof(TenantBackfillState),
        typeof(OffboardedStaffProjection),
        typeof(CustomerAssignmentProjection),
    ];

    /// <summary>Entidades con TenantId que se conservan.</summary>
    public static IReadOnlyList<Type> RetainedEntities { get; } = [];

    public string Service => "Notes";

    public async Task<TenantPurgeOutcome> PurgeAsync(Guid tenantId, CancellationToken ct)
    {
        var notes = db.Notes.IgnoreQueryFilters().Where(n => n.TenantId == tenantId);

        long deleted = 0;
        deleted += await db
            .NoteAttachments.Where(a => notes.Select(n => n.Id).Contains(a.NoteId))
            .ExecuteDeleteAsync(ct);
        deleted += await db.NoteRevisions.Where(r => notes.Select(n => n.Id).Contains(r.NoteId)).ExecuteDeleteAsync(ct);
        deleted += await notes.ExecuteDeleteAsync(ct);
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
        deleted += await db
            .CustomerDirectoryEntries.IgnoreQueryFilters()
            .Where(x => x.TenantId == tenantId)
            .ExecuteDeleteAsync(ct);
        deleted += await db
            .TenantBackfillStates.IgnoreQueryFilters()
            .Where(x => x.TenantId == tenantId)
            .ExecuteDeleteAsync(ct);
        deleted += await db
            .OffboardedStaff.IgnoreQueryFilters()
            .Where(x => x.TenantId == tenantId)
            .ExecuteDeleteAsync(ct);
        deleted += await db
            .CustomerAssignmentProjections.IgnoreQueryFilters()
            .Where(x => x.TenantId == tenantId)
            .ExecuteDeleteAsync(ct);

        return new TenantPurgeOutcome(deleted);
    }
}
