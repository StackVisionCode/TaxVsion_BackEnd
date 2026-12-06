using BuildingBlocks.Authorization;
using BuildingBlocks.Common;
using BuildingBlocks.Tenancy;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using TaxVision.Notification.Application.Abstractions;
using TaxVision.Notification.Application.Common;
using TaxVision.Notification.Application.Consumers;
using TaxVision.Notification.Domain.Catalog;

namespace TaxVision.Notification.Application.PlatformOps;

/// <summary>
/// Correo y campana a los operadores de plataforma con <c>platform.system.health.read</c>. Solo metadatos: servicio,
/// problema, conteo y antigüedad; nunca el cuerpo de un mensaje.
/// </summary>
public static class RaisePlatformOpsAlertHandler
{
    public const string EmailEventKey = "platform.ops_alert.v1";

    private const string SourceEventType = "platform.ops_alert.detected.v1";

    public static async Task Handle(
        RaisePlatformOpsAlert alert,
        NotificationDispatcher dispatcher,
        IRecipientResolver recipientResolver,
        IUserEmailResolver emails,
        IScribeRenderClient scribe,
        IRecipientLocale locales,
        IOptions<PortalOptions> portal,
        BuildingBlocks.Platform.IPlatformSettings platform,
        ICorrelationContext correlation,
        ILogger<RaisePlatformOpsAlert> logger,
        CancellationToken ct
    )
    {
        using (correlation.Push(Correlation.From(alert.CorrelationId, alert.AlertId)))
        {
            const string permission = PlatformPermissions.SystemHealthRead;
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
                    "Ops alert {Problem} for {Service} has no operator with {Permission}.",
                    alert.Problem,
                    alert.Service,
                    permission
                );
                return;
            }

            var consoleBase = portal.Value.ConsoleBase(platform);
            var sender = new OfficeAdminAlertSender(dispatcher, emails, scribe, locales, correlation.CorrelationId);
            await sender.SendAsync(
                new OfficeAdminAlert(
                    PlatformTenant.Id,
                    alert.AlertId,
                    SourceEventType,
                    alert.DetectedAtUtc,
                    NotificationKinds.PlatformOpsAlert,
                    EmailEventKey,
                    new Dictionary<string, object?>
                    {
                        ["service"] = alert.Service,
                        ["problem"] = alert.Problem,
                        ["job"] = alert.Job,
                        ["count"] = alert.Count,
                        ["age_minutes"] = alert.AgeSeconds / 60,
                        ["detected_at"] = ScribeDates.Instant(alert.DetectedAtUtc),
                        ["console_url"] = consoleBase,
                    },
                    new Dictionary<string, string> { ["service"] = alert.Service }
                ),
                recipients,
                ct
            );
        }
    }
}
