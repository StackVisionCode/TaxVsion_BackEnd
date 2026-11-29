using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Options;
using TaxVision.Campaigns.Api.Controllers;
using TaxVision.Campaigns.Application.Campaigns.Channels;
using TaxVision.Campaigns.Application.Campaigns.Commands;
using TaxVision.Campaigns.Domain.Campaigns;
using TaxVision.Campaigns.Tests.Fakes;

namespace TaxVision.Campaigns.Tests.Application;

/// <summary>Interruptor del canal Push: apagado por defecto, se informa al CRM y se aplica al crear.</summary>
public sealed class CampaignChannelAvailabilityTests
{
    private static readonly Guid Tenant = Guid.NewGuid();
    private static readonly Guid User = Guid.NewGuid();

    private static CampaignChannelAvailability Channels(bool pushEnabled = false) =>
        new(Options.Create(new CampaignChannelsOptions { Push = new CampaignChannelSwitch { Enabled = pushEnabled } }));

    [Fact]
    public void Push_is_off_by_default()
    {
        var availability = new CampaignChannelAvailability(Options.Create(new CampaignChannelsOptions()));

        Assert.Equal(new CampaignChannelAvailabilityResponse(true, true, false), availability.Describe());
    }

    [Fact]
    public void The_availability_endpoint_reports_each_channel()
    {
        var controller = new CampaignsController(null!, null!);

        var result = controller.GetChannelAvailability(Channels(pushEnabled: true));

        var ok = Assert.IsType<OkObjectResult>(result);
        Assert.Equal(new CampaignChannelAvailabilityResponse(true, true, true), ok.Value);
    }

    [Fact]
    public async Task Creating_a_push_campaign_while_disabled_is_rejected()
    {
        var campaigns = new FakeCampaignRepository();

        var result = await CreateCampaignHandler.Handle(
            Create(CampaignChannel.Email | CampaignChannel.Push, CampaignPurpose.OfficeUpdate),
            campaigns,
            new FakeUnitOfWork(),
            Channels(),
            CancellationToken.None
        );

        Assert.Equal("Campaign.Channel.Disabled", result.Error.Code);
        Assert.Empty(campaigns.Campaigns);
    }

    [Fact]
    public async Task Creating_without_a_purpose_is_rejected()
    {
        var result = await CreateCampaignHandler.Handle(
            Create(CampaignChannel.Email, purpose: null),
            new FakeCampaignRepository(),
            new FakeUnitOfWork(),
            Channels(),
            CancellationToken.None
        );

        Assert.Equal("Campaign.Purpose.Required", result.Error.Code);
    }

    [Fact]
    public async Task The_response_carries_the_purpose()
    {
        var result = await CreateCampaignHandler.Handle(
            Create(CampaignChannel.Push, CampaignPurpose.OfficeUpdate),
            new FakeCampaignRepository(),
            new FakeUnitOfWork(),
            Channels(pushEnabled: true),
            CancellationToken.None
        );

        Assert.Equal("OfficeUpdate", result.Value.Purpose);
    }

    private static CreateCampaignCommand Create(CampaignChannel channels, CampaignPurpose? purpose) =>
        new(Tenant, User, "Spring", channels, "body", "subj", Purpose: purpose);
}
