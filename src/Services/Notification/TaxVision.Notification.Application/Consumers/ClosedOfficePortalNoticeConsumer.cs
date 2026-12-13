using BuildingBlocks.Common;
using BuildingBlocks.Messaging.AuthIntegrationEvents;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using TaxVision.Notification.Application.Abstractions;
using TaxVision.Notification.Application.Common;

namespace TaxVision.Notification.Application.Consumers;

/// <summary>
/// CP-09 (D-91): la oficina se cerró. Auth manda un aviso por cliente activo de su portal; aquí sale el correo con la
/// fecha hasta la que puede entrar a descargar sus documentos y recibos, y el enlace de entrada del portal. Solo
/// correo: el cliente no tiene campana en una oficina cerrada. El gateway deduplica por evento y destinatario.
/// </summary>
public static class ClosedOfficePortalNoticeConsumer
{
    public const string EmailEventKey = "auth.closed_office_portal_notice.v1";
    public const string TemplateKey = "auth.closed_office_portal_notice";

    public static async Task Handle(
        ClosedOfficePortalNoticeRequestedIntegrationEvent evt,
        IEmailDispatchGateway gateway,
        IScribeRenderClient scribe,
        IRecipientLocale locales,
        IOptions<PortalOptions> portal,
        ICorrelationContext correlation,
        ILogger<ClosedOfficePortalNoticeRequestedIntegrationEvent> logger,
        CancellationToken ct
    )
    {
        if (string.IsNullOrWhiteSpace(evt.Email) || string.IsNullOrWhiteSpace(evt.OfficeHost))
        {
            logger.LogWarning(
                "Closed office portal notice {EventId} for tenant {TenantId} has no address or host.",
                evt.EventId,
                evt.TenantId
            );
            return;
        }

        using (correlation.Push(Correlation.From(evt.CorrelationId, evt.EventId)))
        {
            var locale = await locales.ForUserAsync(evt.TenantId, evt.UserId, ct);
            var loginUrl = $"{TenantEmailLinks.RequiredClientBase(evt.OfficeHost, portal.Value)}/client/auth/login";
            var render = (
                await scribe.RenderForRecipientAsync(
                    EmailEventKey,
                    evt.TenantId,
                    new Dictionary<string, object?>
                    {
                        ["first_name"] = evt.FirstName,
                        ["office_name"] = evt.OfficeName,
                        ["access_until_date"] = ScribeDates.Date(DateOnly.FromDateTime(evt.AccessEndsAtUtc)),
                        ["login_url"] = loginUrl,
                    },
                    ScribeRenderAudience.Client,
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
