using BuildingBlocks.Common;
using BuildingBlocks.Messaging.AuthIntegrationEvents;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using TaxVision.Notification.Application.Abstractions;
using TaxVision.Notification.Application.Common;

namespace TaxVision.Notification.Application.Consumers;

/// <summary>
/// TaxOffix respondió el pedido de exportación de una oficina bloqueada o cerrada. Correo a quien lo pidió: hasta cuándo
/// puede descargar, o por qué no se liberó y que puede pedirlo otra vez. Solo correo: esa oficina no tiene campana.
/// </summary>
public static class OfficeExportDecidedConsumer
{
    public const string EmailEventKey = "auth.office_export_decided.v1";
    public const string TemplateKey = "auth.office_export_decided";

    public static async Task Handle(
        OfficeExportDecidedIntegrationEvent evt,
        IEmailDispatchGateway gateway,
        IScribeRenderClient scribe,
        IRecipientLocale locales,
        IOptions<PortalOptions> portal,
        ICorrelationContext correlation,
        ILogger<OfficeExportDecidedIntegrationEvent> logger,
        CancellationToken ct
    )
    {
        if (string.IsNullOrWhiteSpace(evt.Email) || string.IsNullOrWhiteSpace(evt.OfficeHost))
        {
            logger.LogWarning(
                "Data export decision {EventId} for tenant {TenantId} has no address or host.",
                evt.EventId,
                evt.TenantId
            );
            return;
        }

        using (correlation.Push(Correlation.From(evt.CorrelationId, evt.EventId)))
        {
            var locale = await locales.ForUserAsync(evt.TenantId, evt.UserId, ct);
            var render = (
                await scribe.RenderForRecipientAsync(
                    EmailEventKey,
                    evt.TenantId,
                    new Dictionary<string, object?>
                    {
                        ["first_name"] = evt.FirstName,
                        ["office_name"] = evt.OfficeName,
                        ["ticket_number"] = evt.TicketNumber,
                        ["released"] = evt.Released,
                        ["available_until"] = evt.ReleasedUntilUtc is { } until ? ScribeDates.Instant(until) : null,
                        ["decline_reason"] = evt.DeclineReason,
                        ["office_url"] = TenantEmailLinks.RequiredStaffBase(evt.OfficeHost, portal.Value),
                    },
                    ScribeRenderAudience.Staff,
                    locale,
                    ct
                )
            ).EnsureRendered(EmailEventKey);

            await gateway.QueueEmailAsync(
                render.ToDispatchRequest(
                    tenantId: evt.TenantId,
                    to: evt.Email,
                    templateKey: TemplateKey,
                    relatedEventId: evt.EventId,
                    correlationId: correlation.CorrelationId
                ),
                ct
            );
        }
    }
}
