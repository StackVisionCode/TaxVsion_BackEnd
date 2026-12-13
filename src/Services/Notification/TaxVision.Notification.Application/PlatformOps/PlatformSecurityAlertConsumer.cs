using BuildingBlocks.Authorization;
using BuildingBlocks.Common;
using BuildingBlocks.Messaging.AuthIntegrationEvents;
using BuildingBlocks.Tenancy;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using TaxVision.Notification.Application.Abstractions;
using TaxVision.Notification.Application.Common;
using TaxVision.Notification.Application.Consumers;
using TaxVision.Notification.Domain.Catalog;

namespace TaxVision.Notification.Application.PlatformOps;

/// <summary>
/// SP-37: Auth registró una alerta de seguridad. Correo y campana a los operadores con
/// <c>platform.security.events.read</c>; la campana abre Security → Alerts en la consola. Solo metadatos (la IP llega
/// enmascarada). Auth publica una vez por alerta; el dispatcher deduplica por evento y destinatario.
/// </summary>
public static class PlatformSecurityAlertConsumer
{
    public const string EmailEventKey = "platform.security_alert.v1";

    public static async Task Handle(
        PlatformSecurityAlertRaisedIntegrationEvent evt,
        NotificationDispatcher dispatcher,
        IRecipientResolver recipientResolver,
        IUserEmailResolver emails,
        IScribeRenderClient scribe,
        IRecipientLocale locales,
        IOptions<PortalOptions> portal,
        BuildingBlocks.Platform.IPlatformSettings platform,
        ICorrelationContext correlation,
        ILogger<PlatformSecurityAlertRaisedIntegrationEvent> logger,
        CancellationToken ct
    )
    {
        using (correlation.Push(Correlation.From(evt.CorrelationId, evt.EventId)))
        {
            if (string.IsNullOrWhiteSpace(evt.Kind))
                return;

            const string permission = PlatformPermissions.SecurityEventsRead;
            var recipients = await OfficeAlertRecipients.ResolveSubscribersAsync(
                PlatformTenant.Id,
                permission,
                new RecipientValidation(
                    RequiredCapability: permission,
                    RequiredModule: PermissionModuleMap.ModuleFor(permission)
                ),
                recipientResolver,
                ct
            );
            if (recipients.Count == 0)
            {
                logger.LogWarning(
                    "Security alert {AlertId} ({Kind}) has no operator with {Permission} to receive it.",
                    evt.AlertId,
                    evt.Kind,
                    permission
                );
                return;
            }

            var sender = new OfficeAdminAlertSender(dispatcher, emails, scribe, locales, correlation.CorrelationId);
            await sender.SendAsync(
                new OfficeAdminAlert(
                    PlatformTenant.Id,
                    evt.EventId,
                    PlatformSecurityAlertRaisedIntegrationEvent.MessageType,
                    evt.OccurredOn,
                    NotificationKinds.PlatformSecurityAlert,
                    EmailEventKey,
                    new Dictionary<string, object?>
                    {
                        ["kind"] = evt.Kind,
                        ["count"] = evt.Count,
                        ["window_minutes"] = evt.WindowMinutes,
                        ["office_id"] = evt.SubjectTenantId?.ToString(),
                        ["user_id"] = evt.SubjectUserId?.ToString(),
                        ["ip_address"] = evt.MaskedIp,
                        ["detail"] = evt.Detail,
                        ["detected_at"] = ScribeDates.Instant(evt.DetectedAtUtc),
                        ["console_url"] = $"{portal.Value.ConsoleBase(platform)}/security/alerts",
                    },
                    new Dictionary<string, string>(),
                    evt.AlertId.ToString()
                ),
                recipients,
                ct
            );
        }
    }
}
