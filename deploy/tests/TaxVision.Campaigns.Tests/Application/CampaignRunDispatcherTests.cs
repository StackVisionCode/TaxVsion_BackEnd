using TaxVision.Campaigns.Application.Runs.Commands;
using TaxVision.Campaigns.Domain.Campaigns;
using TaxVision.Campaigns.Domain.FreeChannels;
using TaxVision.Campaigns.Domain.Runs;
using TaxVision.Campaigns.Tests.Fakes;

namespace TaxVision.Campaigns.Tests.Application;

/// <summary>CMP-030: la ventana de frescura de dispositivos sale de la política y viaja en cada dispatch Push.</summary>
public sealed class CampaignRunDispatcherTests
{
    private static readonly Guid Tenant = Guid.NewGuid();
    private static readonly Guid Actor = Guid.NewGuid();

    [Fact]
    public async Task Push_dispatches_carry_the_policy_freshness_window_and_email_does_not()
    {
        var policy = TestPolicies.Default();
        policy.ChangeDeviceFreshness(DeviceFreshness.FromDays(45).Value, "Longer season", Actor, DateTime.UtcNow);
        var campaign = Campaign
            .Create(
                Tenant,
                Actor,
                "News",
                CampaignChannel.Email | CampaignChannel.Push,
                "body",
                "subj",
                CampaignPurpose.OfficeUpdate
            )
            .Value;
        var run = CampaignRun
            .Start(
                Tenant,
                campaign.Id,
                Actor,
                "Manual",
                [
                    new RunRecipientDraft("c-1", CampaignChannel.Push, null, null),
                    new RunRecipientDraft("ana@x.com", CampaignChannel.Email, "ana@x.com", null),
                ]
            )
            .Value;
        var dispatcher = new CampaignRunDispatcher(
            new FakeCampaignRepository(),
            new FakeSenderProfileRepository(),
            new FakeFreeChannelLimitsReader(policy.Limits)
        );

        var dispatches = await dispatcher.StartDispatchingAsync(run, campaign, "corr", CancellationToken.None);

        Assert.Equal(45, dispatches.Single(d => d.Channel == "Push").DeviceMaxIdleDays);
        Assert.Null(dispatches.Single(d => d.Channel == "Email").DeviceMaxIdleDays);
    }
}
