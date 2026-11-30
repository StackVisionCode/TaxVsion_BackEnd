using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Caching.Memory;
using TaxVision.Campaigns.Api.Controllers;
using TaxVision.Campaigns.Application.Campaigns.Channels;
using TaxVision.Campaigns.Application.Campaigns.Commands;
using TaxVision.Campaigns.Domain.Campaigns;
using TaxVision.Campaigns.Domain.FreeChannels;
using TaxVision.Campaigns.Infrastructure.FreeChannels;
using TaxVision.Campaigns.Tests.Fakes;

namespace TaxVision.Campaigns.Tests.Application;

/// <summary>
/// Interruptores de Push e In-App: viven en la política de plataforma (encendidos por defecto), se informan al CRM y se
/// aplican al crear.
/// </summary>
public sealed class CampaignChannelAvailabilityTests
{
    private static readonly Guid Tenant = Guid.NewGuid();
    private static readonly Guid User = Guid.NewGuid();

    private static CampaignChannelAvailability Channels(bool pushEnabled = true, bool inAppEnabled = true) =>
        TestChannels.Availability(pushEnabled, inAppEnabled);

    [Fact]
    public async Task Push_and_in_app_are_on_by_default()
    {
        var availability = new CampaignChannelAvailability(
            new CachedFreeChannelLimitsReader(
                new FakeFreeChannelPolicyRepository(),
                new MemoryCache(new MemoryCacheOptions())
            )
        );

        Assert.Equal(
            new CampaignChannelAvailabilityResponse(true, true, true, true),
            await availability.DescribeAsync(CancellationToken.None)
        );
    }

    [Fact]
    public async Task The_rule_reads_the_switches_from_the_platform_policy()
    {
        var policies = new FakeFreeChannelPolicyRepository();
        var policy = FreeChannelPolicy.CreateDefault(DateTime.UtcNow);
        policy.DisableInApp("Pause in-app", Guid.NewGuid(), DateTime.UtcNow);
        policies.Policies.Add(policy);
        var availability = new CampaignChannelAvailability(
            new CachedFreeChannelLimitsReader(policies, new MemoryCache(new MemoryCacheOptions()))
        );

        Assert.True(await availability.IsAvailableAsync(CampaignChannel.Push, CancellationToken.None));
        Assert.False(await availability.IsAvailableAsync(CampaignChannel.InApp, CancellationToken.None));
    }

    [Fact]
    public async Task The_availability_endpoint_reports_each_channel()
    {
        var controller = new CampaignsController(null!, null!);

        var result = await controller.GetChannelAvailability(
            Channels(pushEnabled: true, inAppEnabled: true),
            CancellationToken.None
        );

        var ok = Assert.IsType<OkObjectResult>(result);
        Assert.Equal(new CampaignChannelAvailabilityResponse(true, true, true, true), ok.Value);
    }

    [Fact]
    public async Task Creating_an_in_app_campaign_while_disabled_is_rejected()
    {
        var campaigns = new FakeCampaignRepository();

        var result = await CreateCampaignHandler.Handle(
            Create(CampaignChannel.Email | CampaignChannel.InApp, CampaignPurpose.OfficeUpdate),
            campaigns,
            new FakeUnitOfWork(),
            Channels(inAppEnabled: false),
            CancellationToken.None
        );

        Assert.Equal("Campaign.Channel.Disabled", result.Error.Code);
        Assert.Equal("InApp", result.Error.Params!["channel"]);
        Assert.Empty(campaigns.Campaigns);
    }

    [Fact]
    public async Task A_disabled_in_app_channel_is_left_out_of_scheduled_sends()
    {
        var usable = await Channels(inAppEnabled: false)
            .UsableAsync(CampaignChannel.Email | CampaignChannel.InApp, CancellationToken.None);

        Assert.Equal(CampaignChannel.Email, usable);
    }

    [Fact]
    public async Task Own_in_app_content_carries_its_expiry_and_button_in_the_response()
    {
        var result = await CreateCampaignHandler.Handle(
            Create(CampaignChannel.InApp, CampaignPurpose.Promotion) with
            {
                Contents = [new ChannelContentInput("InApp", null, "Spring", "Hi", 14, "Appointments")],
            },
            new FakeCampaignRepository(),
            new FakeUnitOfWork(),
            Channels(inAppEnabled: true),
            CancellationToken.None
        );

        var content = Assert.Single(result.Value.Contents);
        Assert.Equal((14, "Appointments"), (content.InAppExpiresAfterDays, content.InAppAction));
    }

    [Fact]
    public async Task Creating_a_push_campaign_while_disabled_is_rejected()
    {
        var campaigns = new FakeCampaignRepository();

        var result = await CreateCampaignHandler.Handle(
            Create(CampaignChannel.Email | CampaignChannel.Push, CampaignPurpose.OfficeUpdate),
            campaigns,
            new FakeUnitOfWork(),
            Channels(pushEnabled: false),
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
