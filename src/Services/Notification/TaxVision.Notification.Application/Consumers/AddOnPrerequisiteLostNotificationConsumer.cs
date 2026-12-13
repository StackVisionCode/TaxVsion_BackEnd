using System.Globalization;
using BuildingBlocks.Common;
using BuildingBlocks.Messaging.SubscriptionIntegrationEvents;
using Microsoft.Extensions.Logging;
using TaxVision.Notification.Application.Abstractions;
using TaxVision.Notification.Application.Common;
using TaxVision.Notification.Domain.Catalog;

namespace TaxVision.Notification.Application.Consumers;

/// <summary>
/// D-61 (PW-26): el plan nuevo ya no da lo que un add-on extiende; el add-on quedó cancelado y sirve hasta el fin de
/// su período. Aviso en la campana del owner (sin correo).
/// </summary>
public static class AddOnPrerequisiteLostNotificationConsumer
{
    public static async Task Handle(
        AddOnPrerequisiteLostIntegrationEvent evt,
        NotificationDispatcher dispatcher,
        IRecipientResolver resolver,
        ICorrelationContext correlation,
        ILogger<AddOnPrerequisiteLostIntegrationEvent> logger,
        CancellationToken ct
    )
    {
        using (correlation.Push(Correlation.From(evt.CorrelationId, evt.EventId)))
        {
            var owner = await resolver.ResolveAsync(
                new TenantOwnerAudience(evt.TenantId),
                RecipientValidation.None,
                ct
            );
            var owners = owner.IsSuccess ? owner.Value : [];
            if (owners.Count == 0)
            {
                logger.LogWarning(
                    "Add-on {TenantAddOnId} was cancelled with no office owner to notify.",
                    evt.TenantAddOnId
                );
                return;
            }

            var accessUntil = evt.AccessUntilUtc.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
            await BillingNotificationPublisher.RecordAsync(
                dispatcher,
                owners,
                evt.TenantId,
                evt.EventId,
                correlation.CorrelationId,
                NotificationKinds.SubscriptionAddOnPrerequisiteLost,
                nameof(AddOnPrerequisiteLostIntegrationEvent),
                evt.OccurredOn,
                "An add-on will end with your plan change",
                $"Your new plan no longer includes what {evt.AddOnName} extends. It stays until {accessUntil} and won't renew.",
                evt.TenantAddOnId.ToString(),
                new Dictionary<string, string> { ["addOnName"] = evt.AddOnName, ["accessUntil"] = accessUntil },
                $"subscription:addon:{evt.TenantAddOnId}:prerequisite-lost",
                ct
            );
        }
    }
}
