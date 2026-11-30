using BuildingBlocks.Common;
using BuildingBlocks.Messaging.CampaignsIntegrationEvents;
using BuildingBlocks.Messaging.CommunicationIntegrationEvents;
using BuildingBlocks.Persistence;
using Microsoft.Extensions.Logging;
using TaxVision.Notification.Application.Abstractions;
using TaxVision.Notification.Application.Email.Sending.Campaign;
using TaxVision.Notification.Domain.Catalog;
using TaxVision.Notification.Domain.Notifications;

namespace TaxVision.Notification.Application.Consumers.Communication;

/// <summary>
/// Communication rechazó un aviso in-app: la fila (oficina + evento + kind + InApp + destinatario) pasa a Failed.
/// Sin kind no se toca nada: varias filas del mismo evento podrían ser candidatas. Si era un aviso de campaña, la
/// unidad vuelve a Campaigns como <c>Failed(content_rejected)</c>, una sola vez.
/// </summary>
public static class InAppRejectedConsumer
{
    public static async Task<CampaignDispatchResultIntegrationEvent?> Handle(
        InAppNotificationRejectedIntegrationEvent evt,
        INotificationLogStatusRepository logs,
        ICampaignDispatchSendRepository campaignSends,
        IUnitOfWork unitOfWork,
        INotificationDispatchMetrics metrics,
        ICorrelationContext correlation,
        ILogger<InAppNotificationRejectedIntegrationEvent> logger,
        CancellationToken ct
    )
    {
        using (correlation.Push(Correlation.From(evt.CorrelationId, evt.EventId)))
        {
            if (evt.TenantId == Guid.Empty)
                return null;
            if (string.IsNullOrWhiteSpace(evt.Kind))
            {
                logger.LogWarning(
                    "In-app rejection for event {SourceEventId} came without kind; no log updated.",
                    evt.SourceEventId
                );
                return null;
            }

            var logFailed = await FailLogAsync(evt, logs, logger, ct);
            var campaignResult = await FailCampaignUnitAsync(evt, campaignSends, ct);
            if (!logFailed && campaignResult is null)
                return null;

            await unitOfWork.SaveChangesAsync(ct);
            if (logFailed)
                metrics.RecordFailed(evt.Kind, "InApp");
            return campaignResult;
        }
    }

    /// <summary>La fila del log pasa a Failed; repetido o sin fila no cambia nada.</summary>
    private static async Task<bool> FailLogAsync(
        InAppNotificationRejectedIntegrationEvent evt,
        INotificationLogStatusRepository logs,
        ILogger logger,
        CancellationToken ct
    )
    {
        var log = await logs.FindByRelatedEventAsync(
            evt.TenantId,
            evt.SourceEventId,
            evt.Kind,
            NotificationChannel.InApp,
            NotificationRecipient.ForUser(evt.RecipientUserId).Value,
            ct
        );
        if (log is null)
        {
            logger.LogInformation(
                "In-app rejection for event {SourceEventId} and kind {Kind} has no matching log.",
                evt.SourceEventId,
                evt.Kind
            );
            return false;
        }

        var reason = string.IsNullOrWhiteSpace(evt.Detail)
            ? $"rejected_by_communication: {evt.Reason}"
            : $"rejected_by_communication: {evt.Reason} ({evt.Detail})";
        // Repetido: la fila ya no está en Sent y se ignora.
        return log.FailAfterSend(reason).IsSuccess;
    }

    /// <summary>Aviso de campaña: su unidad aceptada pasa a Failed y se informa a Campaigns.</summary>
    private static async Task<CampaignDispatchResultIntegrationEvent?> FailCampaignUnitAsync(
        InAppNotificationRejectedIntegrationEvent evt,
        ICampaignDispatchSendRepository campaignSends,
        CancellationToken ct
    )
    {
        if (evt.Kind is not (NotificationKinds.CampaignOfficeUpdate or NotificationKinds.CampaignPromotion))
            return null;
        var send = await campaignSends.FindInAppNoticeAsync(evt.TenantId, evt.SourceEventId, ct);
        if (send is not { CampaignId: { } campaignId, RunId: { } runId } || !send.RejectContent(DateTime.UtcNow))
            return null;

        return new CampaignDispatchResultIntegrationEvent
        {
            TenantId = evt.TenantId,
            CorrelationId = evt.CorrelationId,
            CampaignId = campaignId,
            RunId = runId,
            DispatchId = send.DispatchId,
            Outcome = "Failed",
            Reason = send.FailureReason,
        };
    }
}
