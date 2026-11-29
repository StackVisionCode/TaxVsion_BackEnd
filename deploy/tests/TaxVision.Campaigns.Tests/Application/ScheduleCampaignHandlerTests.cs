using BuildingBlocks.Results;
using TaxVision.Campaigns.Application.Scheduling;
using TaxVision.Campaigns.Application.Scheduling.Commands;
using TaxVision.Campaigns.Domain.Campaigns;
using TaxVision.Campaigns.Tests.Fakes;

namespace TaxVision.Campaigns.Tests.Application;

/// <summary>CMP-024: solo se agenda una campaña lista.</summary>
public sealed class ScheduleCampaignHandlerTests
{
    private static readonly Guid Tenant = Guid.NewGuid();
    private static readonly Guid User = Guid.NewGuid();

    private readonly FakeCampaignRepository _campaigns = new();
    private readonly FakeCampaignScheduleRepository _schedules = new();

    private Campaign AddDraft()
    {
        var campaign = Campaign
            .Create(Tenant, User, "Spring", CampaignChannel.Email, "body", "subj", CampaignPurpose.OfficeUpdate)
            .Value;
        _campaigns.Campaigns.Add(campaign);
        return campaign;
    }

    private Task<Result<CampaignScheduleResponse>> ScheduleAsync(Campaign campaign) =>
        ScheduleCampaignHandler.Handle(
            new ScheduleCampaignCommand(Tenant, campaign.Id, false, DateTime.UtcNow.AddHours(1), null, [], true, User),
            _campaigns,
            _schedules,
            new FakeUnitOfWork(),
            UnknownOfficeZone.Instance,
            CancellationToken.None
        );

    [Fact]
    public async Task Scheduling_a_draft_is_rejected_as_not_ready()
    {
        var result = await ScheduleAsync(AddDraft());

        Assert.Equal(CampaignErrors.NotReady, result.Error);
        Assert.Empty(_schedules.Schedules);
    }

    [Fact]
    public async Task Scheduling_a_ready_campaign_creates_the_schedule()
    {
        var campaign = AddDraft();
        campaign.MarkReady();

        var result = await ScheduleAsync(campaign);

        Assert.True(result.IsSuccess);
        Assert.Single(_schedules.Schedules);
    }

    [Fact]
    public async Task Scheduling_an_archived_campaign_keeps_the_archived_error()
    {
        var campaign = AddDraft();
        campaign.Archive();

        var result = await ScheduleAsync(campaign);

        Assert.Equal(CampaignErrors.Archived, result.Error);
    }
}
