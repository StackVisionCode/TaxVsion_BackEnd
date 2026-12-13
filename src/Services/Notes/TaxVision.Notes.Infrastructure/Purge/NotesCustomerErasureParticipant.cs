using BuildingBlocks.CustomerVisibility;
using BuildingBlocks.Messaging.CustomerIntegrationEvents;
using Microsoft.EntityFrameworkCore;
using TaxVision.Notes.Domain.Notes;
using TaxVision.Notes.Infrastructure.Persistence;

namespace TaxVision.Notes.Infrastructure.Purge;

/// <summary>
/// PB-07: borra de verdad las notas del cliente (con adjuntos y versiones anteriores) y sus filas de directorio y
/// asignación. Los binarios de los adjuntos llevan <c>RelatedCustomerId</c> y los borra CloudStorage.
/// </summary>
public sealed class NotesCustomerErasureParticipant(NotesDbContext db) : ICustomerErasureParticipant
{
    public string Service => "Notes";

    public async Task<CustomerErasureOutcome> EraseAsync(Guid tenantId, Guid customerId, CancellationToken ct)
    {
        var noteIds = db
            .Notes.IgnoreQueryFilters()
            .Where(n =>
                n.TenantId == tenantId
                && n.Reference.TargetType == NoteTargetType.Customer
                && n.Reference.TargetId == customerId
            )
            .Select(n => n.Id);

        long deleted = 0;
        deleted += await db.NoteAttachments.Where(a => noteIds.Contains(a.NoteId)).ExecuteDeleteAsync(ct);
        deleted += await db.NoteRevisions.Where(r => noteIds.Contains(r.NoteId)).ExecuteDeleteAsync(ct);
        deleted += await db
            .Notes.IgnoreQueryFilters()
            .Where(n =>
                n.TenantId == tenantId
                && n.Reference.TargetType == NoteTargetType.Customer
                && n.Reference.TargetId == customerId
            )
            .ExecuteDeleteAsync(ct);
        deleted += await db
            .CustomerDirectoryEntries.IgnoreQueryFilters()
            .Where(x => x.TenantId == tenantId && x.CustomerId == customerId)
            .ExecuteDeleteAsync(ct);
        // Deja la marca de borrado: un snapshot de asignaciones tardío no lo vuelve a crear.
        deleted += await CustomerAssignmentErasure.ForgetCustomerAsync(db, tenantId, customerId, ct);

        return new CustomerErasureOutcome(0, deleted);
    }
}
