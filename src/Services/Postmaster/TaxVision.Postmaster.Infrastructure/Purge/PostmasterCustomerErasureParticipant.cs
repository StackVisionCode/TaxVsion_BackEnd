using BuildingBlocks.Messaging.CustomerIntegrationEvents;
using BuildingBlocks.Tenancy;
using Microsoft.EntityFrameworkCore;
using TaxVision.Postmaster.Application.Abstractions;
using TaxVision.Postmaster.Infrastructure.Persistence;

namespace TaxVision.Postmaster.Infrastructure.Purge;

/// <summary>
/// D-82 (PB-07): "Delete client" en Postmaster. Los envíos a los correos propios del cliente quedan sin dirección,
/// nombre, asunto, clave ni payload del proveedor. Con un correo compartido no se sabe de qué cliente era el envío: solo
/// se anonimiza el destinatario que coincide. Se conservan fecha, estado, proveedor y conteos.
/// </summary>
public sealed class PostmasterCustomerErasureParticipant(PostmasterDbContext db) : IPostmasterCustomerErasure
{
    /// <summary>Lo que se conserva: el registro técnico de los envíos, sin datos personales.</summary>
    public const string DeliveryHistory = "DeliveryHistory";

    public const string ErasedAddress = "erased@erased.invalid";
    public const string ErasedSubject = "Erased";
    private const string ErasedKeyPrefix = "erased:";

    public string Service => PostmasterTenantPurgeParticipant.ServiceName;

    public async Task<CustomerErasureOutcome> EraseAsync(
        Guid tenantId,
        IReadOnlyCollection<string> ownEmails,
        IReadOnlyCollection<string> sharedEmails,
        CancellationToken ct
    )
    {
        if (tenantId == PlatformTenant.Id || tenantId == Guid.Empty)
            return new CustomerErasureOutcome(0, 0);

        var shared = Normalize(sharedEmails);
        var own = Normalize(ownEmails).Except(shared).ToList();
        var all = own.Concat(shared).ToList();
        if (all.Count == 0)
            return new CustomerErasureOutcome(0, 0);

        // Las direcciones se guardan en minúsculas y la intercalación no distingue mayúsculas.
        var matched = db
            .SentMessageRecipients.IgnoreQueryFilters()
            .Where(r => r.TenantId == tenantId && all.Contains(r.Address));
        var ownMessageIds = db
            .SentMessageRecipients.IgnoreQueryFilters()
            .Where(r => r.TenantId == tenantId && own.Contains(r.Address))
            .Select(r => r.SentMessageId);

        // Payload del proveedor: todo el envío si era del cliente; con correo compartido, solo su destinatario.
        await db
            .SentMessageEvents.IgnoreQueryFilters()
            .Where(e =>
                e.TenantId == tenantId
                && (e.RawPayload != null || e.Reason != null)
                && (
                    ownMessageIds.Contains(e.SentMessageId)
                    || (e.RecipientId != null && matched.Any(r => r.Id == e.RecipientId))
                )
            )
            .ExecuteUpdateAsync(
                s => s.SetProperty(e => e.RawPayload, (string?)null).SetProperty(e => e.Reason, (string?)null),
                ct
            );

        long anonymized = await db
            .SentMessages.IgnoreQueryFilters()
            .Where(m => m.TenantId == tenantId && m.Subject != ErasedSubject && ownMessageIds.Contains(m.Id))
            .ExecuteUpdateAsync(s => s.SetProperty(m => m.Subject, ErasedSubject), ct);

        // El motivo de un rechazo suele citar la dirección: se reemplaza y queda el diagnóstico.
        foreach (var email in all)
        {
            var messageIds = db
                .SentMessageRecipients.IgnoreQueryFilters()
                .Where(r => r.TenantId == tenantId && r.Address == email)
                .Select(r => r.SentMessageId);
            await db
                .SentMessages.IgnoreQueryFilters()
                .Where(m =>
                    m.TenantId == tenantId
                    && m.ErrorReason != null
                    && m.ErrorReason.Contains(email)
                    && messageIds.Contains(m.Id)
                )
                .ExecuteUpdateAsync(
                    s => s.SetProperty(m => m.ErrorReason, m => m.ErrorReason!.Replace(email, ErasedAddress)),
                    ct
                );
            await db
                .DeliveryAttempts.IgnoreQueryFilters()
                .Where(a =>
                    a.TenantId == tenantId
                    && a.FailureReason != null
                    && a.FailureReason.Contains(email)
                    && messageIds.Contains(a.SentMessageId)
                )
                .ExecuteUpdateAsync(
                    s => s.SetProperty(a => a.FailureReason, a => a.FailureReason!.Replace(email, ErasedAddress)),
                    ct
                );

            // La clave del envío puede llevar la dirección dentro (por ejemplo, la de una invitación). Una reserva aún
            // sin envío caduca sola: aquí no se sabe de quién es.
            // IgnoreQueryFilters: consumidor sin oficina en contexto; se filtra por la del evento.
            await db
                .EmailIdempotencies.IgnoreQueryFilters()
                .Where(e =>
                    e.TenantId == tenantId
                    && e.IdempotencyKey.Contains(email)
                    && e.SentMessageId != null
                    && messageIds.Contains(e.SentMessageId.Value)
                )
                .ExecuteDeleteAsync(ct);
            // IgnoreQueryFilters: consumidor sin oficina en contexto; se filtra por la del evento.
            await db
                .SentMessages.IgnoreQueryFilters()
                .Where(m => m.TenantId == tenantId && m.IdempotencyKey.Contains(email) && messageIds.Contains(m.Id))
                .ExecuteUpdateAsync(
                    s => s.SetProperty(m => m.IdempotencyKey, m => ErasedKeyPrefix + m.Id.ToString()),
                    ct
                );
            // Avisos del proveedor que no se ataron a ningún envío: son solo diagnóstico y no tienen oficina.
            await db
                .UnmatchedDeliveryFeedback.Where(f => f.RawPayload != null && f.RawPayload.Contains(email))
                .ExecuteUpdateAsync(s => s.SetProperty(f => f.RawPayload, (string?)null), ct);
        }

        // Al final: la dirección es la que permite encontrar los envíos.
        anonymized += await matched.ExecuteUpdateAsync(
            s =>
                s.SetProperty(r => r.Address, ErasedAddress)
                    .SetProperty(r => r.DisplayName, (string?)null)
                    .SetProperty(r => r.ErrorReason, (string?)null),
            ct
        );

        return new CustomerErasureOutcome(anonymized, 0, Retained: anonymized > 0 ? [DeliveryHistory] : []);
    }

    private static List<string> Normalize(IReadOnlyCollection<string> emails) =>
        emails
            .Where(e => !string.IsNullOrWhiteSpace(e))
            .Select(e => e.Trim().ToLowerInvariant())
            .Distinct(StringComparer.Ordinal)
            .ToList();
}
