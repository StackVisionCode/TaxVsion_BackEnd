using BuildingBlocks.Authorization;
using BuildingBlocks.Common;
using BuildingBlocks.Messaging.SignatureIntegrationEvents;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using TaxVision.Notification.Application.Abstractions;
using TaxVision.Notification.Application.Common;
using TaxVision.Notification.Domain.Catalog;

namespace TaxVision.Notification.Application.Consumers.Signature;

/// <summary>
/// Un formulario intentó enviar una solicitud de firma automáticamente y la oficina no tenía cuota (F5): quedó sin
/// enviar. Avisa al dueño y a quien administra las solicitudes de firma, campana y correo en el idioma de cada uno,
/// con el nombre de la solicitud y nada del cliente. Signature fija el <c>EventId</c> por solicitud: un aviso por
/// solicitud y destinatario.
/// </summary>
public static class SignatureAutoSendBlockedByQuotaConsumer
{
    public const string EmailEventKey = "sig.auto_send_blocked_by_quota.v1";

    private const string SourceEventType = "signature.auto_send_blocked_by_quota.v1";

    public static async Task Handle(
        SignatureAutoSendBlockedByQuotaIntegrationEvent evt,
        NotificationDispatcher dispatcher,
        IRecipientResolver recipientResolver,
        IUserEmailResolver emails,
        IScribeRenderClient scribe,
        ITenantHostResolver hosts,
        IOptions<PortalOptions> portal,
        IRecipientLocale locales,
        ICorrelationContext correlation,
        ILogger<SignatureAutoSendBlockedByQuotaIntegrationEvent> logger,
        CancellationToken ct
    )
    {
        using (correlation.Push(Correlation.From(evt.CorrelationId, evt.EventId)))
        {
            if (evt.TenantId == Guid.Empty)
            {
                logger.LogWarning("Signature quota notice {EventId} arrived without a tenant; ignored.", evt.EventId);
                return;
            }

            var recipients = await OfficeAdminAlertSender.RecipientsAsync(
                evt.TenantId,
                SignaturePermissions.RequestManage,
                recipientResolver,
                ct
            );
            if (recipients.Count == 0)
                return;

            var staffBase = TenantEmailLinks.StaffBase(await hosts.ResolveHostAsync(evt.TenantId, ct), portal.Value);
            var requestUrl = $"{staffBase.TrimEnd('/')}/signature/requests/{evt.SignatureRequestId:D}";
            var sender = new OfficeAdminAlertSender(dispatcher, emails, scribe, locales, correlation.CorrelationId);
            await sender.SendAsync(Alert(evt, requestUrl), recipients, ct);
        }
    }

    private static OfficeAdminAlert Alert(SignatureAutoSendBlockedByQuotaIntegrationEvent evt, string requestUrl)
    {
        var title = string.IsNullOrWhiteSpace(evt.Title) ? "Untitled request" : evt.Title.Trim();
        return new OfficeAdminAlert(
            evt.TenantId,
            evt.EventId,
            SourceEventType,
            evt.OccurredOn,
            NotificationKinds.SignatureAutoSendBlockedByQuota,
            EmailEventKey,
            new Dictionary<string, object?>
            {
                ["request_title"] = title,
                ["resets_at"] = ScribeDates.Instant(evt.PeriodEndUtc),
                ["request_url"] = requestUrl,
            },
            new Dictionary<string, string> { ["title"] = title },
            evt.SignatureRequestId.ToString()
        );
    }
}
