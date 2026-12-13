using System.Security.Cryptography;
using BuildingBlocks.Common;
using BuildingBlocks.Messaging.ClientFormsIntegrationEvents;
using BuildingBlocks.Messaging.CloudStorageIntegrationEvents;
using Microsoft.Extensions.Logging;
using TaxVision.Notification.Application.Abstractions;
using TaxVision.Notification.Application.Common;

namespace TaxVision.Notification.Application.Consumers;

/// <summary>
/// SP-06: manda al destinatario externo el código de un solo uso para abrir un documento compartido.
/// El correo y el código llegan cifrados; si no abren con la atadura esperada, no sale nada.
/// </summary>
public static class ShareRecipientCodeRequestedConsumer
{
    private const string TemplateKey = "storage.share_code.v1";

    public static async Task Handle(
        ShareRecipientCodeRequestedIntegrationEvent evt,
        IProtectedPayloadCodec codec,
        IEmailDispatchGateway gateway,
        IScribeRenderClient scribeClient,
        ICorrelationContext correlation,
        ILogger<ShareRecipientCodeRequestedIntegrationEvent> logger,
        CancellationToken ct
    )
    {
        var correlationId = string.IsNullOrWhiteSpace(evt.CorrelationId)
            ? evt.EventId.ToString("N")
            : evt.CorrelationId;
        using (correlation.Push(correlationId))
        {
            ShareRecipientCodePayload content;
            try
            {
                content = codec.Unprotect<ShareRecipientCodePayload>(
                    evt.Payload,
                    ShareRecipientCodeSchemas.Code,
                    ShareRecipientCodeSchemas.Binding(evt.TenantId, evt.ChallengeId)
                );
            }
            catch (Exception ex) when (ex is CryptographicException or ArgumentException)
            {
                // Reintentar no arregla un sobre que no corresponde: se descarta.
                logger.LogWarning(
                    "Security: discarded share recipient code {ChallengeId} for tenant {TenantId}; protected payload validation failed.",
                    evt.ChallengeId,
                    evt.TenantId
                );
                return;
            }

            var render = (
                await scribeClient.RenderAsync(
                    TemplateKey,
                    evt.TenantId,
                    new Dictionary<string, object?>
                    {
                        ["code"] = content.Code,
                        ["expires_at"] = ScribeDates.Instant(evt.ExpiresAtUtc),
                        ["language"] = content.Language,
                    },
                    ScribeRenderAudience.Client,
                    ScribeReader.From(content.Language),
                    ct
                )
            ).EnsureRendered(TemplateKey);

            var result = await gateway.QueueEmailAsync(
                render.ToDispatchRequest(
                    tenantId: evt.TenantId,
                    to: content.Email,
                    templateKey: TemplateKey,
                    relatedEventId: evt.EventId,
                    correlationId: correlationId
                ),
                ct
            );
            if (!result.IsSuccess)
                logger.LogWarning(
                    "Share recipient code email failed for share {ShareLinkId}: {Error}",
                    evt.ShareLinkId,
                    result.Error
                );
        }
    }
}
