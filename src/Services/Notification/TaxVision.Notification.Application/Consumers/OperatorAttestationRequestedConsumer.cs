using BuildingBlocks.Common;
using BuildingBlocks.Messaging.AuthIntegrationEvents;
using BuildingBlocks.Platform;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using TaxVision.Notification.Application.Abstractions;
using TaxVision.Notification.Application.Common;
using TaxVision.Notification.Domain.Catalog;

namespace TaxVision.Notification.Application.Consumers;

/// <summary>
/// DV2-22: correo al operador que todavía no firmó la versión vigente del aviso de confidencialidad, con el enlace a
/// la consola. Solo lleva el número de versión, nunca el texto. Dedupe por evento y destinatario: un reintento de Auth
/// repite el id del evento y no sale un segundo correo.
/// </summary>
public static class OperatorAttestationRequestedConsumer
{
    public const string EmailEventKey = "auth.operator_attestation_requested.v1";

    public static async Task Handle(
        OperatorAttestationRequestedIntegrationEvent evt,
        NotificationDispatcher dispatcher,
        IUserEmailResolver emails,
        IScribeRenderClient scribe,
        IOptions<PortalOptions> portal,
        IPlatformSettings platform,
        IRecipientLocale locales,
        ICorrelationContext correlation,
        ILogger<OperatorAttestationRequestedIntegrationEvent> logger,
        CancellationToken ct
    )
    {
        using (correlation.Push(Correlation.From(evt.CorrelationId, evt.EventId)))
        {
            var to = await emails.ResolveAsync(evt.TenantId, evt.UserId, ct);
            if (string.IsNullOrWhiteSpace(to))
            {
                logger.LogWarning(
                    "Operator notice signature request for user {UserId} has no email address; nothing is sent.",
                    evt.UserId
                );
                return;
            }

            var consoleBase = portal.Value.ConsoleBase(platform);
            var locale = await locales.ForUserAsync(evt.TenantId, evt.UserId, ct);
            var render = (
                await scribe.RenderForRecipientAsync(
                    EmailEventKey,
                    evt.TenantId,
                    new Dictionary<string, object?>
                    {
                        ["notice_version"] = evt.NoticeVersion,
                        ["console_url"] = consoleBase,
                    },
                    ScribeRenderAudience.Staff,
                    locale,
                    ct
                )
            ).EnsureRendered(EmailEventKey);

            await dispatcher.DispatchAsync(
                new NotificationIntent(
                    NotificationKinds.AuthOperatorAttestationRequested,
                    evt.TenantId,
                    new NotificationTarget(evt.UserId, to, Locale: locale),
                    evt.EventId,
                    "auth.operator_attestation.requested.v1",
                    evt.OccurredOn,
                    correlation.CorrelationId
                ) with
                {
                    Email = new EmailContent(
                        EmailEventKey,
                        new Dictionary<string, object?>(),
                        ScribeRenderAudience.Staff,
                        TemplateKey: NotificationKinds.AuthOperatorAttestationRequested,
                        Render: (_, _) => Task.FromResult(render)
                    ),
                },
                ct
            );
        }
    }
}
