using System.Globalization;
using BuildingBlocks.Authorization;
using BuildingBlocks.Common;
using BuildingBlocks.Messaging.SignatureIntegrationEvents;
using Microsoft.Extensions.Logging;
using TaxVision.Notification.Application.Common;
using TaxVision.Notification.Domain.Catalog;
using TaxVision.Notification.Domain.Preferences;

namespace TaxVision.Notification.Application.Consumers.Signature;

/// <summary>
/// SP-19 (D-98): los enlaces de firma abiertos de la oficina que no vencían ahora vencen. Avisa a la
/// audiencia del evento (admins de firma) una sola vez por oficina y fecha, para que reenvíe lo pendiente.
/// </summary>
public static class SignatureLinksExpirationAssignedConsumer
{
    public const string EmailEventKey = "sig.links_expiration_assigned.v1";

    public static async Task Handle(
        SignatureLinksExpirationAssignedIntegrationEvent evt,
        OffboardingNoticeSender sender,
        ICorrelationContext correlation,
        ILogger<SignatureLinksExpirationAssignedIntegrationEvent> logger,
        CancellationToken ct
    )
    {
        using (correlation.Push(Correlation.From(evt.CorrelationId, evt.EventId)))
        {
            var permission = string.IsNullOrWhiteSpace(evt.AudiencePermission)
                ? SignaturePermissions.RequestManage
                : evt.AudiencePermission;
            var recipients = await sender.ByPermissionsAsync(evt.TenantId, [permission], ct);
            if (recipients.Count == 0)
            {
                logger.LogWarning(
                    "Signing link expiration notice for tenant {TenantId} has no recipient.",
                    evt.TenantId
                );
                return;
            }

            var expiresOn = evt.ExpiresAtUtc.ToString("MMMM d, yyyy", CultureInfo.InvariantCulture);
            var links = evt.RequestCount == 1 ? "1 signing link" : $"{evt.RequestCount} signing links";
            var link = await sender.StaffLinkAsync(evt.TenantId, "/signature", ct);

            await sender.SendAsync(
                new OffboardingNoticeContext(
                    evt.TenantId,
                    evt.EventId,
                    evt.OccurredOn,
                    "signature.links_expiration_assigned.v1",
                    NotificationKinds.SignatureLinksExpirationAssigned,
                    NotificationCategory.DocumentsAndSignatures,
                    EmailEventKey,
                    link,
                    null,
                    $"signature.links_expiration_assigned:{evt.ExpiresAtUtc:yyyyMMdd}",
                    // Un reintento del backfill con otro EventId no repite correo ni push.
                    DeliveryKey: $"links:{evt.ExpiresAtUtc:yyyyMMdd}"
                ),
                [
                    new OffboardingNotice(
                        recipients,
                        "Your open signing links now expire",
                        $"{links} that never expired will expire on {expiresOn}. "
                            + "Resend any that are still waiting so your clients get a fresh link.",
                        new Dictionary<string, object?>
                        {
                            ["request_count"] = evt.RequestCount,
                            ["expires_on"] = expiresOn,
                            ["requests_url"] = link,
                        },
                        new Dictionary<string, string>
                        {
                            ["count"] = evt.RequestCount.ToString(CultureInfo.InvariantCulture),
                            ["expiresAtUtc"] = evt.ExpiresAtUtc.ToString("O", CultureInfo.InvariantCulture),
                        }
                    ),
                ],
                ct
            );
        }
    }
}
