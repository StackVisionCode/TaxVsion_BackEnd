using BuildingBlocks.Common;
using BuildingBlocks.Messaging.AuthIntegrationEvents;
using BuildingBlocks.Tenancy;
using Microsoft.Extensions.Logging;
using TaxVision.Notification.Application.Abstractions;
using TaxVision.Notification.Application.Common;
using TaxVision.Notification.Domain.Catalog;

namespace TaxVision.Notification.Application.Consumers;

/// <summary>
/// V2-F3-L03: aviso a los administradores de la oficina (dueño y quien tiene <c>settings.manage</c>) cuando el equipo
/// de seguridad cortó todas sus sesiones para contener un incidente. No lleva el detalle del incidente ni quién lo
/// hizo. Auth fija el <c>EventId</c> por concesión: un aviso por destinatario.
/// </summary>
public static class OfficeSessionsRevokedNoticeConsumer
{
    public const string EmailEventKey = "auth.office_sessions_revoked_notice.v1";

    /// <summary>Quien administra la oficina, además del dueño.</summary>
    public const string AdminPermission = OfficeComplianceRecipients.SettingsManagePermission;

    private const string SourceEventType = "auth.office_sessions_revoked.v1";

    public static async Task Handle(
        OfficeSessionsRevokedIntegrationEvent evt,
        NotificationDispatcher dispatcher,
        IRecipientResolver recipientResolver,
        IUserEmailResolver emails,
        IScribeRenderClient scribe,
        IRecipientLocale locales,
        ICorrelationContext correlation,
        ILogger<OfficeSessionsRevokedIntegrationEvent> logger,
        CancellationToken ct
    )
    {
        using (correlation.Push(Correlation.From(evt.CorrelationId, evt.EventId)))
        {
            if (evt.TenantId == Guid.Empty || evt.TenantId == PlatformTenant.Id)
            {
                logger.LogWarning(
                    "Office sessions notice {EventId} arrived without a customer office; ignored.",
                    evt.EventId
                );
                return;
            }

            var recipients = await OfficeAdminAlertSender.RecipientsAsync(
                evt.TenantId,
                AdminPermission,
                recipientResolver,
                ct
            );
            if (recipients.Count == 0)
            {
                logger.LogWarning(
                    "Office sessions notice {EventId} for tenant {TenantId} has no administrator to receive it.",
                    evt.EventId,
                    evt.TenantId
                );
                return;
            }

            var alert = new OfficeAdminAlert(
                evt.TenantId,
                evt.EventId,
                SourceEventType,
                evt.OccurredOn,
                NotificationKinds.AuthOfficeSessionsRevoked,
                EmailEventKey,
                new Dictionary<string, object?>
                {
                    ["revoked_count"] = evt.RevokedSessionCount,
                    ["revoked_at"] = ScribeDates.Instant(evt.OccurredOn),
                },
                new Dictionary<string, string>(),
                evt.GrantId.ToString()
            );
            var sender = new OfficeAdminAlertSender(dispatcher, emails, scribe, locales, correlation.CorrelationId);
            await sender.SendAsync(alert, recipients, ct);
        }
    }
}
