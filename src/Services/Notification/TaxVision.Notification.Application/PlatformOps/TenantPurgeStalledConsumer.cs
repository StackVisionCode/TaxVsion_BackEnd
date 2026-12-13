using BuildingBlocks.Authorization;
using BuildingBlocks.Common;
using BuildingBlocks.Messaging.TenantIntegrationEvents;
using BuildingBlocks.Tenancy;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using TaxVision.Notification.Application.Abstractions;
using TaxVision.Notification.Application.Common;
using TaxVision.Notification.Application.Consumers;
using TaxVision.Notification.Domain.Catalog;

namespace TaxVision.Notification.Application.PlatformOps;

/// <summary>
/// CP-11: la purga de una oficina se estancó. Correo y campana a los operadores con <c>platform.system.health.read</c>;
/// la campana abre la oficina en la consola, donde está el informe de la purga. Solo la oficina, los servicios sin
/// acuse y los intentos. Tenant lo publica una vez por corrida; el dispatcher deduplica por evento y destinatario.
/// </summary>
public static class TenantPurgeStalledConsumer
{
    public const string EmailEventKey = "platform.tenant_purge_stalled.v1";

    public static async Task Handle(
        TenantPurgeStalledIntegrationEvent evt,
        NotificationDispatcher dispatcher,
        IRecipientResolver recipientResolver,
        IUserEmailResolver emails,
        IScribeRenderClient scribe,
        IRecipientLocale locales,
        IOptions<PortalOptions> portal,
        BuildingBlocks.Platform.IPlatformSettings platform,
        ICorrelationContext correlation,
        ILogger<TenantPurgeStalledIntegrationEvent> logger,
        CancellationToken ct
    )
    {
        using (correlation.Push(Correlation.From(evt.CorrelationId, evt.EventId)))
        {
            if (evt.OfficeTenantId == Guid.Empty || evt.OfficeTenantId == PlatformTenant.Id)
                return;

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
                    "Stalled purge of tenant {TenantId} has no operator with {Permission} to receive it.",
                    evt.OfficeTenantId,
                    permission
                );
                return;
            }

            var office = evt.OfficeTenantId.ToString();
            var services = string.Join(", ", evt.PendingServices);
            var sender = new OfficeAdminAlertSender(dispatcher, emails, scribe, locales, correlation.CorrelationId);
            await sender.SendAsync(
                new OfficeAdminAlert(
                    PlatformTenant.Id,
                    evt.EventId,
                    TenantPurgeStalledIntegrationEvent.MessageType,
                    evt.OccurredOn,
                    NotificationKinds.TenantPurgeStalled,
                    EmailEventKey,
                    new Dictionary<string, object?>
                    {
                        ["office_id"] = office,
                        ["pending_services"] = services,
                        ["attempts"] = evt.Attempts,
                        ["stalled_at"] = ScribeDates.Instant(evt.StalledAtUtc),
                        ["console_url"] = $"{portal.Value.ConsoleBase(platform)}/offices/{office}",
                    },
                    new Dictionary<string, string> { ["services"] = services },
                    office
                ),
                recipients,
                ct
            );
        }
    }
}
