using BuildingBlocks.Messaging.SubscriptionIntegrationEvents;
using Microsoft.Extensions.Logging.Abstractions;
using TaxVision.Notification.Application.Consumers;

namespace TaxVision.Notification.Tests.Delivery;

// D-61 (PW-26): el owner recibe en la campana que un add-on se canceló porque el plan ya no da su requisito.
public sealed class AddOnPrerequisiteLostDeliveryTests
{
    [Fact]
    public async Task The_owner_gets_an_in_app_notice_with_the_date_access_ends()
    {
        var recorder = DeliveryCase.Recorder();

        await AddOnPrerequisiteLostNotificationConsumer.Handle(
            new AddOnPrerequisiteLostIntegrationEvent
            {
                EventId = DeliveryCase.EventId,
                TenantId = DeliveryCase.TenantId,
                OccurredOn = DeliveryCase.OccurredOn,
                CorrelationId = "corr",
                TenantAddOnId = DeliveryCase.ResourceId,
                AddOnCode = "mailbox.extra",
                AddOnName = "Extra mailbox",
                MissingKey = "feature.shared_mailbox",
                AccessUntilUtc = new DateTime(2026, 12, 31, 0, 0, 0, DateTimeKind.Utc),
            },
            recorder.Dispatcher,
            new DeliveryCase.PortalResolver(DeliveryCase.StaffUserId),
            recorder.Correlation,
            NullLogger<AddOnPrerequisiteLostIntegrationEvent>.Instance,
            CancellationToken.None
        );

        var line = Assert.Single(recorder.Lines(), l => l.StartsWith("inapp ", StringComparison.Ordinal));
        Assert.Contains("kind=subscription.addon_prerequisite_lost", line);
        Assert.Contains("addOnName=Extra mailbox", line);
        Assert.Contains("accessUntil=2026-12-31", line);
        Assert.DoesNotContain(recorder.Lines(), l => l.StartsWith("email ", StringComparison.Ordinal));
    }
}
