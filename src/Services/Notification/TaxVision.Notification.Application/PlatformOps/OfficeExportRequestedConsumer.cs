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
/// Una oficina bloqueada o cerrada pidió la exportación de sus datos, o el pedido sigue sin respuesta. Correo y campana
/// a los operadores que pueden liberarla (<c>platform.tenants.exports.release</c>); los dos abren la oficina en la
/// consola. El detalle del pedido (motivo, nota y contacto) solo se ve en la consola.
/// </summary>
public static class OfficeExportRequestedConsumer
{
    public const string EmailEventKey = "platform.office_export_requested.v1";

    public static async Task Handle(
        OfficeExportRequestedIntegrationEvent evt,
        NotificationDispatcher dispatcher,
        IRecipientResolver recipientResolver,
        IUserEmailResolver emails,
        IScribeRenderClient scribe,
        IRecipientLocale locales,
        IOptions<PortalOptions> portal,
        BuildingBlocks.Platform.IPlatformSettings platform,
        ICorrelationContext correlation,
        ILogger<OfficeExportRequestedIntegrationEvent> logger,
        CancellationToken ct
    )
    {
        using (correlation.Push(Correlation.From(evt.CorrelationId, evt.EventId)))
        {
            if (evt.OfficeTenantId == Guid.Empty || evt.OfficeTenantId == PlatformTenant.Id)
                return;

            const string permission = PlatformPermissions.TenantsExportsRelease;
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
                    "Data export request {RequestId} of tenant {TenantId} has no operator with {Permission} to receive it.",
                    evt.RequestId,
                    evt.OfficeTenantId,
                    permission
                );
                return;
            }

            var office = evt.OfficeTenantId.ToString();
            var sender = new OfficeAdminAlertSender(dispatcher, emails, scribe, locales, correlation.CorrelationId);
            await sender.SendAsync(
                new OfficeAdminAlert(
                    PlatformTenant.Id,
                    evt.EventId,
                    OfficeExportRequestedIntegrationEvent.MessageType,
                    evt.OccurredOn,
                    evt.IsReminder
                        ? NotificationKinds.OfficeExportRequestWaiting
                        : NotificationKinds.OfficeExportRequested,
                    EmailEventKey,
                    new Dictionary<string, object?>
                    {
                        ["office_name"] = evt.OfficeName,
                        ["ticket_number"] = evt.TicketNumber,
                        ["is_closed"] = string.Equals(evt.OfficeState, "Closed", StringComparison.Ordinal),
                        ["requested_by"] = evt.RequestedByName,
                        ["requested_at"] = ScribeDates.Instant(evt.RequestedAtUtc),
                        ["is_reminder"] = evt.IsReminder,
                        ["console_url"] = $"{portal.Value.ConsoleBase(platform)}/offices/{office}",
                    },
                    new Dictionary<string, string> { ["office"] = evt.OfficeName, ["ticket"] = evt.TicketNumber },
                    office
                ),
                recipients,
                ct
            );
        }
    }
}
