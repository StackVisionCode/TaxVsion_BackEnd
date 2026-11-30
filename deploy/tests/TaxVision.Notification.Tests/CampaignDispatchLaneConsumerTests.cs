using BuildingBlocks.Messaging.CampaignsIntegrationEvents;
using TaxVision.Notification.Application.Consumers.Campaigns;

namespace TaxVision.Notification.Tests;

/// <summary>Carril de campañas: Email, Push e In-App se envían aquí; SMS lo envía su propio servicio.</summary>
public sealed class CampaignDispatchLaneConsumerTests
{
    [Theory]
    [InlineData("InApp")]
    [InlineData("inapp")]
    public void In_app_dispatches_are_forwarded_to_the_campaign_lane(string channel)
    {
        var evt = Dispatch(channel);

        var command = CampaignDispatchLaneConsumer.Handle(evt);

        Assert.NotNull(command);
        Assert.Same(evt, command.Request);
    }

    [Fact]
    public void Sms_dispatches_stay_out() => Assert.Null(CampaignDispatchLaneConsumer.Handle(Dispatch("Sms")));

    private static CampaignDispatchRequestedIntegrationEvent Dispatch(string channel) =>
        new()
        {
            TenantId = Guid.NewGuid(),
            CampaignId = Guid.NewGuid(),
            RunId = Guid.NewGuid(),
            RecipientId = Guid.NewGuid(),
            AttemptNo = 1,
            DispatchId = "d-1",
            Channel = channel,
            ContactRef = Guid.NewGuid().ToString("N"),
        };
}
