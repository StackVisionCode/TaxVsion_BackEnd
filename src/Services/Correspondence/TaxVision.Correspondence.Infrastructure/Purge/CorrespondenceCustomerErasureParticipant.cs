using BuildingBlocks.CustomerVisibility;
using BuildingBlocks.Messaging.CustomerIntegrationEvents;
using BuildingBlocks.Tenancy;
using Microsoft.EntityFrameworkCore;
using TaxVision.Correspondence.Infrastructure.Persistence;

namespace TaxVision.Correspondence.Infrastructure.Purge;

/// <summary>
/// PB-07: borra el correo del cliente borrado: recibidos (con destinatarios, copias y adjuntos), borradores y enviados,
/// avisos de entrega, sus hilos, el correo sin cliente que llegó desde sus direcciones y sus proyecciones. Cada correo
/// tiene un solo cliente; un hilo que todavía tiene correo de otro solo pierde el vínculo. Los binarios de los adjuntos
/// son del cliente en CloudStorage y los borra ese servicio. La auditoría del buzón se conserva (decisión del dueño).
/// </summary>
public sealed class CorrespondenceCustomerErasureParticipant(CorrespondenceDbContext db) : ICustomerErasureParticipant
{
    public const string RetainedMailboxAudit = "MailboxAudit";

    public string Service => CorrespondenceTenantPurgeParticipant.ServiceName;

    public async Task<CustomerErasureOutcome> EraseAsync(Guid tenantId, Guid customerId, CancellationToken ct)
    {
        if (tenantId == PlatformTenant.Id || tenantId == Guid.Empty || customerId == Guid.Empty)
            return new CustomerErasureOutcome(0, 0);

        var addresses = await db
            .CustomerEmailAddresses.IgnoreQueryFilters()
            .Where(a => a.TenantId == tenantId && a.CustomerId == customerId)
            .Select(a => a.EmailAddress)
            .ToListAsync(ct);

        var emails = db
            .IncomingEmails.IgnoreQueryFilters()
            .Where(e => e.TenantId == tenantId && e.CustomerId == customerId)
            .Select(e => e.Id);
        var drafts = db
            .Drafts.IgnoreQueryFilters()
            .Where(d => d.TenantId == tenantId && d.CustomerId == customerId)
            .Select(d => d.Id);

        long deleted = 0;
        deleted += await db
            .DeliveryNotices.IgnoreQueryFilters()
            .Where(n => n.TenantId == tenantId && (n.CustomerId == customerId || drafts.Contains(n.DraftId)))
            .ExecuteDeleteAsync(ct);
        deleted += await db
            .DraftAttachments.IgnoreQueryFilters()
            .Where(a => drafts.Contains(a.DraftId))
            .ExecuteDeleteAsync(ct);
        deleted += await db
            .DraftRecipients.IgnoreQueryFilters()
            .Where(r => drafts.Contains(r.DraftId))
            .ExecuteDeleteAsync(ct);
        deleted += await db
            .Drafts.IgnoreQueryFilters()
            .Where(d => d.TenantId == tenantId && d.CustomerId == customerId)
            .ExecuteDeleteAsync(ct);
        deleted += await db
            .IncomingEmailAttachments.IgnoreQueryFilters()
            .Where(a => emails.Contains(a.IncomingEmailId))
            .ExecuteDeleteAsync(ct);
        deleted += await db
            .IncomingEmailMailboxes.IgnoreQueryFilters()
            .Where(m => emails.Contains(m.IncomingEmailId))
            .ExecuteDeleteAsync(ct);
        deleted += await db
            .IncomingEmailRecipients.IgnoreQueryFilters()
            .Where(r => emails.Contains(r.IncomingEmailId))
            .ExecuteDeleteAsync(ct);
        deleted += await db
            .IncomingEmails.IgnoreQueryFilters()
            .Where(e => e.TenantId == tenantId && e.CustomerId == customerId)
            .ExecuteDeleteAsync(ct);

        // Hilo del cliente: se borra si ya no le queda nada; si le queda correo de otro, solo pierde el vínculo.
        var threads = db
            .EmailThreads.IgnoreQueryFilters()
            .Where(t => t.TenantId == tenantId && t.CustomerId == customerId);
        deleted += await threads
            .Where(t =>
                !db.IncomingEmails.IgnoreQueryFilters().Any(e => e.EmailThreadId == t.Id)
                && !db.Drafts.IgnoreQueryFilters().Any(d => d.EmailThreadId == t.Id)
                && !db.DeliveryNotices.IgnoreQueryFilters().Any(n => n.EmailThreadId == t.Id)
            )
            .ExecuteDeleteAsync(ct);
        long anonymized = await threads.ExecuteUpdateAsync(
            setters => setters.SetProperty(t => t.CustomerId, (Guid?)null),
            ct
        );

        if (addresses.Count > 0)
            deleted += await db
                .UnmatchedIncomingEmails.IgnoreQueryFilters()
                .Where(u => u.TenantId == tenantId && addresses.Contains(u.FromAddress))
                .ExecuteDeleteAsync(ct);

        deleted += await db
            .CustomerEmailAddresses.IgnoreQueryFilters()
            .Where(a => a.TenantId == tenantId && a.CustomerId == customerId)
            .ExecuteDeleteAsync(ct);
        // Deja la marca de borrado: un snapshot de asignaciones tardío no lo vuelve a crear.
        deleted += await CustomerAssignmentErasure.ForgetCustomerAsync(db, tenantId, customerId, ct);

        return new CustomerErasureOutcome(anonymized, deleted, Retained: [RetainedMailboxAudit]);
    }
}
