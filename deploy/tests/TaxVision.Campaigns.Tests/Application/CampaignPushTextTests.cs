using Microsoft.Extensions.Logging.Abstractions;
using TaxVision.Campaigns.Application.Campaigns.Channels;
using TaxVision.Campaigns.Application.Campaigns.Commands;
using TaxVision.Campaigns.Application.Runs.Commands;
using TaxVision.Campaigns.Domain.Campaigns;
using TaxVision.Campaigns.Tests.Fakes;

namespace TaxVision.Campaigns.Tests.Application;

/// <summary>El texto que sale por Push (propio o, si falta, el base) cumple sus límites al crear, editar y enviar.</summary>
public sealed class CampaignPushTextTests
{
    private static readonly Guid Tenant = Guid.NewGuid();
    private static readonly Guid User = Guid.NewGuid();
    private static readonly string LongBody = new('b', 241);

    private readonly FakeCampaignRepository _campaigns = new();

    private static CampaignChannelAvailability PushOn() => TestChannels.Availability(pushEnabled: true);

    private Campaign AddDraft(CampaignChannel channels, string message)
    {
        var campaign = Campaign
            .Create(Tenant, User, "Spring", channels, message, null, CampaignPurpose.Promotion)
            .Value;
        _campaigns.Campaigns.Add(campaign);
        return campaign;
    }

    [Fact]
    public async Task Creating_a_push_campaign_whose_base_message_is_too_long_is_rejected()
    {
        var result = await CreateCampaignHandler.Handle(
            new CreateCampaignCommand(
                Tenant,
                User,
                "Spring",
                CampaignChannel.Push,
                LongBody,
                null,
                Purpose: CampaignPurpose.Promotion
            ),
            _campaigns,
            new FakeUnitOfWork(),
            PushOn(),
            CancellationToken.None
        );

        Assert.Equal("Campaign.Content.PushBodyTooLong", result.Error.Code);
        Assert.Empty(_campaigns.Campaigns);
    }

    [Fact]
    public async Task Creating_with_own_push_content_accepts_a_long_base_message()
    {
        var result = await CreateCampaignHandler.Handle(
            new CreateCampaignCommand(
                Tenant,
                User,
                "Spring",
                CampaignChannel.Email | CampaignChannel.Push,
                LongBody,
                "Spring news",
                [new ChannelContentInput("Push", null, "Spring sale", "Hi {{first_name}}")],
                CampaignPurpose.Promotion
            ),
            _campaigns,
            new FakeUnitOfWork(),
            PushOn(),
            CancellationToken.None
        );

        Assert.True(result.IsSuccess);
    }

    [Fact]
    public async Task Adding_push_over_a_long_base_message_is_rejected_on_edit()
    {
        var campaign = AddDraft(CampaignChannel.Email, LongBody);
        var unitOfWork = new FakeUnitOfWork();

        var result = await UpdateCampaignHandler.Handle(
            new UpdateCampaignCommand(
                Tenant,
                campaign.Id,
                "Spring",
                CampaignChannel.Email | CampaignChannel.Push,
                LongBody,
                null
            ),
            _campaigns,
            unitOfWork,
            PushOn(),
            CancellationToken.None
        );

        Assert.Equal("Campaign.Content.PushBodyTooLong", result.Error.Code);
        Assert.Equal(0, unitOfWork.SaveChangesCallCount);
    }

    // CA-01: un borrador ya no sale por send-now; su texto se valida al pasarlo a Ready.
    [Fact]
    public async Task Sending_now_a_draft_whose_push_base_message_is_too_long_is_rejected()
    {
        var campaign = AddDraft(CampaignChannel.Push, LongBody);
        var runs = new FakeCampaignRunRepository();
        var bus = new FakeMessageBus();
        var unitOfWork = new FakeUnitOfWork();
        TestRunFlow.Route(bus, runs, _campaigns, new FakeCampaignScheduleRepository(), unitOfWork);

        var result = await StartCampaignRunHandler.Handle(
            new StartCampaignRunCommand(Tenant, campaign.Id, User, [new StartRunRecipient("customer:1", null, null)]),
            _campaigns,
            new FakeEmailUnsubscribeRepository(),
            new FakeMarketingConsentRepository(),
            new FakeOfficeFooterRefRepository(),
            new CampaignRunStarter(
                new FakeWalletSpendClient(),
                _campaigns,
                new FakeCorrelationContext(),
                new FakeTenantEntitlementModulesReader(),
                NullLogger<CampaignRunStarter>.Instance
            ),
            bus,
            CancellationToken.None
        );

        Assert.Equal(CampaignErrors.NotReady, result.Error);
        Assert.Empty(runs.Runs);
    }
}
