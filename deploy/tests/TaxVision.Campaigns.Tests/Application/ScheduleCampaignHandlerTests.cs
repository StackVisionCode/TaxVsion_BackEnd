using BuildingBlocks.Results;
using TaxVision.Campaigns.Application.FreeChannels;
using TaxVision.Campaigns.Application.Scheduling;
using TaxVision.Campaigns.Application.Scheduling.Commands;
using TaxVision.Campaigns.Domain.Campaigns;
using TaxVision.Campaigns.Domain.FreeChannels;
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
        ScheduleAsync(
            new ScheduleCampaignCommand(Tenant, campaign.Id, false, DateTime.UtcNow.AddHours(1), null, [], true, User)
        );

    private Task<Result<CampaignScheduleResponse>> ScheduleAsync(
        ScheduleCampaignCommand command,
        FreeChannelsMode mode = FreeChannelsMode.Measure,
        ListLogger<FreeChannelGuard>? log = null
    ) =>
        ScheduleCampaignHandler.Handle(
            command,
            _campaigns,
            _schedules,
            new FakeUnitOfWork(),
            UnknownOfficeZone.Instance,
            TestFreeChannelGuard.Create(new FakeCampaignRunRepository(), mode: mode, logger: log),
            CancellationToken.None
        );

    private ScheduleCampaignCommand EveryFifteenMinutes(CampaignChannel channels)
    {
        var campaign = Campaign
            .Create(Tenant, User, "Reminder", channels, "body", "subj", CampaignPurpose.OfficeUpdate)
            .Value;
        campaign.MarkReady();
        _campaigns.Campaigns.Add(campaign);
        return new ScheduleCampaignCommand(
            Tenant,
            campaign.Id,
            true,
            DateTime.UtcNow.AddHours(1),
            15,
            [],
            true,
            User,
            Frequency: TaxVision.Campaigns.Domain.Scheduling.RecurrenceFrequency.Custom
        );
    }

    // CMP-016: con Enforce, Push cada 15 minutos se rechaza al agendar.
    [Fact]
    public async Task A_push_schedule_every_fifteen_minutes_is_rejected_when_enforcing()
    {
        var result = await ScheduleAsync(EveryFifteenMinutes(CampaignChannel.Push), FreeChannelsMode.Enforce);

        Assert.Equal("Campaign.Schedule.IntervalTooShort", result.Error.Code);
        Assert.Empty(_schedules.Schedules);
    }

    [Fact]
    public async Task In_measure_mode_the_short_push_schedule_is_kept_and_logged()
    {
        var log = new ListLogger<FreeChannelGuard>();

        var result = await ScheduleAsync(EveryFifteenMinutes(CampaignChannel.Push), FreeChannelsMode.Measure, log);

        Assert.True(result.IsSuccess);
        Assert.Contains(log.Messages, m => m.Contains("recurrence_too_short") && m.Contains("Measure"));
    }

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
