using BuildingBlocks.Common;
using BuildingBlocks.Messaging.PlatformIntegrationEvents;
using TaxVision.Notification.Application.Abstractions;
using TaxVision.Notification.Application.Common;
using TaxVision.Notification.Domain.Catalog;

namespace TaxVision.Notification.Application.Consumers;

/// <summary>
/// F1-10 (PC-03): un operador de TaxOffix actuó sobre la oficina. Campana al dueño y a quien administra la oficina,
/// sin notas, IP ni operador (D-21); el detalle está en "TaxOffix access". Idempotente por <c>EventId</c>.
/// </summary>
public static class TaxOffixAccessRecordedConsumer
{
    private const string Title = "TaxOffix accessed your office";
    private const string Body =
        "Our team worked on your office. See what was done and the support ticket in Settings > TaxOffix access.";

    public static async Task Handle(
        TaxOffixAccessRecordedIntegrationEvent evt,
        NotificationDispatcher dispatcher,
        IRecipientResolver recipientResolver,
        ICorrelationContext correlation,
        CancellationToken ct
    )
    {
        using (correlation.Push(Correlation.From(evt.CorrelationId, evt.EventId)))
        {
            var recipients = await OfficeAdminAlertSender.RecipientsAsync(
                evt.TenantId,
                OfficeComplianceRecipients.SettingsManagePermission,
                recipientResolver,
                ct
            );
            foreach (var userId in recipients)
                await dispatcher.DispatchAsync(
                    new NotificationIntent(
                        NotificationKinds.PlatformTaxOffixAccessRecorded,
                        evt.TenantId,
                        new NotificationTarget(userId),
                        evt.EventId,
                        "platform.taxoffix_access.recorded.v1",
                        evt.OccurredOn,
                        correlation.CorrelationId,
                        InApp: new InAppContent(
                            ResourceId: evt.AuditEntryId.ToString(),
                            FallbackTitle: Title,
                            FallbackBody: Body
                        )
                    ),
                    ct
                );
        }
    }
}
