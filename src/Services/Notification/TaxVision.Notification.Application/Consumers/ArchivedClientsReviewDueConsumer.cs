using System.Globalization;
using BuildingBlocks.Common;
using BuildingBlocks.Messaging.CustomerIntegrationEvents;
using BuildingBlocks.Tenancy;
using Microsoft.Extensions.Logging;
using TaxVision.Notification.Application.Abstractions;
using TaxVision.Notification.Application.Common;
using TaxVision.Notification.Domain.Catalog;

namespace TaxVision.Notification.Application.Consumers;

/// <summary>
/// PB-14 (D-95): revisión mensual. Correo y campana al dueño y a quien tiene <c>settings.manage</c> con cuántos clientes
/// archivados llevan los años configurados sin actividad y el enlace a la lista. No nombra clientes ni borra nada:
/// el administrador decide y usa "Delete client". El <c>EventId</c> deduplica por destinatario.
/// </summary>
public static class ArchivedClientsReviewDueConsumer
{
    public const string EmailEventKey = "customer.archived_clients_review_due.v1";

    /// <summary>Quien administra la oficina, además del dueño.</summary>
    public const string AdminPermission = OfficeComplianceRecipients.SettingsManagePermission;

    private const string SourceEventType = "customer.archived_clients_review_due.v1";

    public static async Task Handle(
        ArchivedClientsReviewDueIntegrationEvent evt,
        NotificationDispatcher dispatcher,
        IRecipientResolver recipientResolver,
        IUserEmailResolver emails,
        IScribeRenderClient scribe,
        IRecipientLocale locales,
        PushLinks links,
        ICorrelationContext correlation,
        ILogger<ArchivedClientsReviewDueIntegrationEvent> logger,
        CancellationToken ct
    )
    {
        using (correlation.Push(Correlation.From(evt.CorrelationId, evt.EventId)))
        {
            if (evt.TenantId == Guid.Empty || evt.TenantId == PlatformTenant.Id || evt.StaleCount <= 0)
                return;

            var recipients = await OfficeAdminAlertSender.RecipientsAsync(
                evt.TenantId,
                AdminPermission,
                recipientResolver,
                ct
            );
            if (recipients.Count == 0)
            {
                logger.LogWarning(
                    "Archived client review {ReviewId} for tenant {TenantId} has no administrator to receive it.",
                    evt.ReviewId,
                    evt.TenantId
                );
                return;
            }

            var listUrl = $"{await links.StaffBaseAsync(evt.TenantId, ct)}/clients/archived-review";
            var sender = new OfficeAdminAlertSender(dispatcher, emails, scribe, locales, correlation.CorrelationId);
            await sender.SendAsync(
                new OfficeAdminAlert(
                    evt.TenantId,
                    evt.EventId,
                    SourceEventType,
                    evt.OccurredOn,
                    NotificationKinds.CustomerArchivedClientsReviewDue,
                    EmailEventKey,
                    new Dictionary<string, object?>
                    {
                        ["client_count"] = evt.StaleCount,
                        ["inactive_years"] = evt.InactiveYears,
                        ["action_url"] = listUrl,
                    },
                    new Dictionary<string, string>
                    {
                        ["count"] = evt.StaleCount.ToString(CultureInfo.InvariantCulture),
                        ["years"] = evt.InactiveYears.ToString(CultureInfo.InvariantCulture),
                    },
                    evt.ReviewId.ToString()
                ),
                recipients,
                ct
            );
        }
    }
}
