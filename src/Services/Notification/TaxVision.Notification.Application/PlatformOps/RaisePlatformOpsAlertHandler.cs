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
/// Un correo y una campana por operador de plataforma con <c>platform.system.health.read</c>, con todos los problemas.
/// Solo metadatos: servicio, problema, conteo y antigüedad; nunca el cuerpo de un mensaje.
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
                    "Ops alert with {Count} problems has no operator with {Permission}.",
                    alert.Issues.Count,
                    permission
                );
                return;
            }

            var services = ServicesLabel(alert.Issues);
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
                        ["service"] = services,
                        ["issues"] = alert
                            .Issues.Select(issue => new Dictionary<string, object?>
                            {
                                ["service"] = issue.Service,
                                ["problem"] = issue.Problem,
                                ["job"] = issue.Job,
                                ["count"] = issue.Count,
                                ["age_minutes"] = issue.AgeSeconds / 60,
                            })
                            .ToList(),
                        ["detected_at"] = ScribeDates.Instant(alert.DetectedAtUtc),
                        ["console_url"] = consoleBase,
                    },
                    new Dictionary<string, string> { ["service"] = services }
                ),
                recipients,
                ct
            );
        }
    }

    // "billing" o "billing +2": el asunto y la campana caben en una línea.
    private static string ServicesLabel(IReadOnlyList<PlatformOpsIssue> issues)
    {
        var services = issues.Select(i => i.Service).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        return services.Count == 1 ? services[0] : $"{services[0]} +{services.Count - 1}";
    }
}
