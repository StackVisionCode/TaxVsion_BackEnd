using BuildingBlocks.Common;
using BuildingBlocks.Messaging.AuthIntegrationEvents;
using BuildingBlocks.Tenancy;
using Microsoft.Extensions.Logging;
using TaxVision.Notification.Application.Abstractions;
using TaxVision.Notification.Application.Common;
using TaxVision.Notification.Domain.Catalog;

namespace TaxVision.Notification.Application.Consumers;

/// <summary>
/// DV2-22: aviso de un incidente de seguridad a los administradores de la oficina afectada: el dueño y quien tiene
/// <c>settings.manage</c> (<see cref="OfficeAdminAlertSender"/>), correo y campana en el idioma de cada uno. Solo lleva
/// los datos de esa oficina. Auth fija el <c>EventId</c> por incidente y oficina: un aviso por destinatario.
/// </summary>
public static class SecurityIncidentOfficeNoticeConsumer
{
    public const string EmailEventKey = "auth.security_incident_office_notice.v1";

    /// <summary>Quien administra la oficina, además del dueño.</summary>
    public const string AdminPermission = OfficeComplianceRecipients.SettingsManagePermission;

    private const string SourceEventType = "auth.security_incident.office_notice_requested.v1";

    public static async Task Handle(
        SecurityIncidentOfficeNoticeRequestedIntegrationEvent evt,
        NotificationDispatcher dispatcher,
        IRecipientResolver recipientResolver,
        IUserEmailResolver emails,
        IScribeRenderClient scribe,
        IRecipientLocale locales,
        ICorrelationContext correlation,
        ILogger<SecurityIncidentOfficeNoticeRequestedIntegrationEvent> logger,
        CancellationToken ct
    )
    {
        using (correlation.Push(Correlation.From(evt.CorrelationId, evt.EventId)))
        {
            if (evt.TenantId == Guid.Empty || evt.TenantId == PlatformTenant.Id)
            {
                logger.LogWarning(
                    "Security incident notice {EventId} arrived without a customer office; ignored.",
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
                    "Security incident {IncidentId} notice for tenant {TenantId} has no administrator to receive it.",
                    evt.IncidentId,
                    evt.TenantId
                );
                return;
            }

            var sender = new OfficeAdminAlertSender(dispatcher, emails, scribe, locales, correlation.CorrelationId);
            await sender.SendAsync(Alert(evt), recipients, ct);
        }
    }

    private static OfficeAdminAlert Alert(SecurityIncidentOfficeNoticeRequestedIntegrationEvent evt) =>
        new(
            evt.TenantId,
            evt.EventId,
            SourceEventType,
            evt.OccurredOn,
            NotificationKinds.AuthSecurityIncidentOfficeNotice,
            EmailEventKey,
            new Dictionary<string, object?>
            {
                ["discovered_at"] = ScribeDates.Instant(evt.DiscoveredAtUtc),
                ["severity"] = evt.Severity,
                ["affected_count"] = evt.AffectedCount,
                ["data_encryption"] = evt.DataEncryption,
            },
            new Dictionary<string, string>
            {
                ["affected_count"] = evt.AffectedCount.ToString(System.Globalization.CultureInfo.InvariantCulture),
            },
            evt.IncidentId.ToString()
        );
}
