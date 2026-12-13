using System.Linq.Expressions;
using BuildingBlocks.CustomerVisibility;
using BuildingBlocks.Messaging.CustomerIntegrationEvents;
using BuildingBlocks.Tenancy;
using Microsoft.EntityFrameworkCore;
using TaxVision.Notification.Domain.Notifications;
using TaxVision.Notification.Infrastructure.Persistence;

namespace TaxVision.Notification.Infrastructure.Purge;

/// <summary>
/// PB-07: "Delete client" en Notification. Los avisos y correos al cliente (por su correo, el de su cuenta de portal o
/// su usuario) quedan en el historial de envíos sin destinatario, asunto, variables ni cuerpo. Se borran los tokens
/// push, las preferencias y el directorio de su cuenta de portal, y su correo, política de contacto y asignación.
/// La bandeja in-app la guarda Communication.
/// </summary>
public sealed class NotificationCustomerErasureParticipant(NotificationDbContext db) : ICustomerErasureParticipant
{
    /// <summary>Lo que se conserva: el historial de envíos, sin datos personales.</summary>
    public const string DeliveryHistory = "DeliveryHistory";

    public const string ErasedRecipient = "erased";
    public const string ErasedEmail = "erased@erased.invalid";
    public const string ErasedSubject = "Erased";

    public string Service => NotificationTenantPurge.ServiceName;

    public async Task<CustomerErasureOutcome> EraseAsync(Guid tenantId, Guid customerId, CancellationToken ct)
    {
        if (tenantId == PlatformTenant.Id || tenantId == Guid.Empty || customerId == Guid.Empty)
            return new CustomerErasureOutcome(0, 0);

        var userIds = await db
            .CustomerPortalAccountProjections.IgnoreQueryFilters()
            .Where(p => p.TenantId == tenantId && p.CustomerId == customerId)
            .Select(p => p.UserId)
            .Distinct()
            .ToListAsync(ct);
        var emails = await db
            .CustomerEmailDirectoryEntries.IgnoreQueryFilters()
            .Where(e => e.TenantId == tenantId && e.CustomerId == customerId && e.NormalizedEmail != string.Empty)
            .Select(e => e.NormalizedEmail)
            .ToListAsync(ct);
        emails.AddRange(
            await db
                .UserEmailDirectoryEntries.IgnoreQueryFilters()
                .Where(e => e.TenantId == tenantId && userIds.Contains(e.UserId) && e.Email != string.Empty)
                .Select(e => e.Email)
                .ToListAsync(ct)
        );
        emails = emails.Distinct(StringComparer.OrdinalIgnoreCase).ToList();

        var recipients = new List<string>(emails);
        foreach (var userId in userIds)
        {
            recipients.Add(NotificationRecipient.ForUser(userId).Value);
            recipients.Add(NotificationRecipient.ForPushTarget(userId).Value);
        }

        long anonymized = await EraseLogsAsync(tenantId, l => recipients.Contains(l.Recipient), ct);
        foreach (var userId in userIds)
        {
            // Avisos por dispositivo: "{usuario}:{dispositivo}".
            var device = $"{userId:N}:";
            anonymized += await EraseLogsAsync(tenantId, l => l.Recipient.StartsWith(device), ct);
        }
        anonymized += await EraseEmailsAsync(tenantId, emails, ct);

        long deleted = 0;
        deleted += await db
            .PushDeviceTokens.IgnoreQueryFilters()
            .Where(t => t.TenantId == tenantId && userIds.Contains(t.UserId))
            .ExecuteDeleteAsync(ct);
        deleted += await db
            .UserNotificationPreferences.IgnoreQueryFilters()
            .Where(p => p.TenantId == tenantId && userIds.Contains(p.UserId))
            .ExecuteDeleteAsync(ct);
        deleted += await db
            .UserEmailDirectoryEntries.IgnoreQueryFilters()
            .Where(e => e.TenantId == tenantId && userIds.Contains(e.UserId))
            .ExecuteDeleteAsync(ct);
        deleted += await db
            .CustomerEmailDirectoryEntries.IgnoreQueryFilters()
            .Where(e => e.TenantId == tenantId && e.CustomerId == customerId)
            .ExecuteDeleteAsync(ct);
        deleted += await db
            .CustomerContactPolicyProjections.IgnoreQueryFilters()
            .Where(p => p.TenantId == tenantId && p.CustomerId == customerId)
            .ExecuteDeleteAsync(ct);
        // Deja la marca de borrado: un snapshot de asignaciones tardío no lo vuelve a crear.
        deleted += await CustomerAssignmentErasure.ForgetCustomerAsync(db, tenantId, customerId, ct);
        // Al final: es la que dice qué usuarios son del cliente.
        deleted += await db
            .CustomerPortalAccountProjections.IgnoreQueryFilters()
            .Where(p => p.TenantId == tenantId && p.CustomerId == customerId)
            .ExecuteDeleteAsync(ct);

        return new CustomerErasureOutcome(anonymized, deleted, Retained: anonymized > 0 ? [DeliveryHistory] : []);
    }

    private async Task<long> EraseLogsAsync(
        Guid tenantId,
        Expression<Func<NotificationLog, bool>> match,
        CancellationToken ct
    )
    {
        var logs = db.NotificationLogs.IgnoreQueryFilters().Where(l => l.TenantId == tenantId).Where(match);
        // Primero los intentos: después el destinatario ya no los encuentra.
        await db
            .NotificationDispatchAttempts.IgnoreQueryFilters()
            .Where(a => a.TenantId == tenantId && a.Metadata != null && logs.Any(l => l.Id == a.NotificationLogId))
            .ExecuteUpdateAsync(s => s.SetProperty(a => a.Metadata, (string?)null), ct);
        return await logs.ExecuteUpdateAsync(
            s =>
                s.SetProperty(l => l.Recipient, ErasedRecipient)
                    .SetProperty(l => l.Subject, ErasedSubject)
                    .SetProperty(l => l.RenderedVariables, (string?)null)
                    .SetProperty(l => l.Error, (string?)null),
            ct
        );
    }

    private async Task<long> EraseEmailsAsync(Guid tenantId, List<string> emails, CancellationToken ct)
    {
        if (emails.Count == 0)
            return 0;

        var messageIds = await db
            .OutboundEmailMessages.IgnoreQueryFilters()
            .Where(m => m.TenantId == tenantId && m.Recipients.Any(r => emails.Contains(r.Address)))
            .Select(m => m.Id)
            .ToListAsync(ct);
        if (messageIds.Count == 0)
            return 0;

        long anonymized = await db
            .OutboundEmailMessages.IgnoreQueryFilters()
            .Where(m =>
                messageIds.Contains(m.Id)
                && (m.Subject != ErasedSubject || m.HtmlBody != string.Empty || m.TextBody != string.Empty)
            )
            .ExecuteUpdateAsync(
                s =>
                    s.SetProperty(m => m.Subject, ErasedSubject)
                        .SetProperty(m => m.HtmlBody, string.Empty)
                        .SetProperty(m => m.TextBody, string.Empty),
                ct
            );
        // Solo las direcciones del cliente; las copias al equipo quedan.
        anonymized += await db
            .EmailRecipients.IgnoreQueryFilters()
            .Where(r => messageIds.Contains(r.MessageId) && emails.Contains(r.Address))
            .ExecuteUpdateAsync(
                s => s.SetProperty(r => r.Address, ErasedEmail).SetProperty(r => r.Name, (string?)null),
                ct
            );
        await db
            .EmailDeliveryLogs.IgnoreQueryFilters()
            .Where(l => messageIds.Contains(l.MessageId) && l.Detail != null)
            .ExecuteUpdateAsync(s => s.SetProperty(l => l.Detail, (string?)null), ct);
        return anonymized;
    }
}
