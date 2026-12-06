using BuildingBlocks.Common;
using BuildingBlocks.Messaging.AuthIntegrationEvents;
using BuildingBlocks.Tenancy;
using Microsoft.Extensions.Logging;
using TaxVision.Notification.Application.Abstractions;
using TaxVision.Notification.Application.Common;
using TaxVision.Notification.Domain.Catalog;

namespace TaxVision.Notification.Application.Consumers;

/// <summary>
/// DV2-05: aviso a los administradores de la oficina (dueño y quien tiene <c>settings.manage</c>) cuando la concesión
/// de emergencia empieza o termina. No lleva el detalle del incidente ni quién la pidió. Auth fija el <c>EventId</c>
/// por concesión y estado: un aviso por destinatario.
/// </summary>
public static class EmergencyAccessOfficeNoticeConsumer
{
    public const string EmailEventKey = "auth.emergency_access_office_notice.v1";

    /// <summary>Quien administra la oficina, además del dueño.</summary>
    public const string AdminPermission = OfficeComplianceRecipients.SettingsManagePermission;

    private const string SourceEventType = "auth.emergency_access_grant.changed.v1";

    public static async Task Handle(
        EmergencyAccessGrantChangedIntegrationEvent evt,
        NotificationDispatcher dispatcher,
        IRecipientResolver recipientResolver,
        IUserEmailResolver emails,
        IScribeRenderClient scribe,
        IRecipientLocale locales,
        ICorrelationContext correlation,
        ILogger<EmergencyAccessGrantChangedIntegrationEvent> logger,
        CancellationToken ct
    )
    {
        using (correlation.Push(Correlation.From(evt.CorrelationId, evt.EventId)))
        {
            if (evt.TenantId == Guid.Empty || evt.TenantId == PlatformTenant.Id)
            {
                logger.LogWarning(
                    "Emergency access notice {EventId} arrived without a customer office; ignored.",
                    evt.EventId
                );
                return;
            }

            var alert = Alert(evt);
            if (alert is null)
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
                    "Emergency access grant {GrantId} notice for tenant {TenantId} has no administrator to receive it.",
                    evt.GrantId,
                    evt.TenantId
                );
                return;
            }

            var sender = new OfficeAdminAlertSender(dispatcher, emails, scribe, locales, correlation.CorrelationId);
            await sender.SendAsync(alert, recipients, ct);
        }
    }

    // Activa: empezó; vencida, revocada o soltada: terminó. Otro estado no se avisa.
    private static OfficeAdminAlert? Alert(EmergencyAccessGrantChangedIntegrationEvent evt)
    {
        var (kind, variables) = evt.Status switch
        {
            "Active" => (
                NotificationKinds.AuthEmergencyAccessStarted,
                new Dictionary<string, object?>
                {
                    ["change"] = "started",
                    ["expires_at"] = ScribeDates.Instant(evt.ExpiresAtUtc),
                }
            ),
            "Expired" or "Revoked" or "Released" => (
                NotificationKinds.AuthEmergencyAccessEnded,
                new Dictionary<string, object?>
                {
                    ["change"] = "ended",
                    ["ended_at"] = ScribeDates.Instant(evt.EndedAtUtc ?? evt.OccurredOn),
                }
            ),
            _ => (null, null),
        };
        if (kind is null)
            return null;

        return new OfficeAdminAlert(
            evt.TenantId,
            evt.EventId,
            SourceEventType,
            evt.OccurredOn,
            kind,
            EmailEventKey,
            variables!,
            new Dictionary<string, string>(),
            evt.GrantId.ToString()
        );
    }
}
