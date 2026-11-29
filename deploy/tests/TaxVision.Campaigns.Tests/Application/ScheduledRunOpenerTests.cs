using Microsoft.Extensions.Options;
using TaxVision.Campaigns.Application.Campaigns.Channels;
using TaxVision.Campaigns.Application.FreeChannels;
using TaxVision.Campaigns.Application.Runs.Audience;
using TaxVision.Campaigns.Application.Runs.Commands;
using TaxVision.Campaigns.Application.Scheduling;
using TaxVision.Campaigns.Application.Scheduling.Commands;
using TaxVision.Campaigns.Domain.Campaigns;
using TaxVision.Campaigns.Domain.FreeChannels;
using TaxVision.Campaigns.Domain.Scheduling;
using TaxVision.Campaigns.Tests.Fakes;

namespace TaxVision.Campaigns.Tests.Application;

/// <summary>CMP-017: un agendado con Push en las horas silenciosas de la oficina (21:00–08:00) espera a las 08:00.</summary>
public sealed class ScheduledRunOpenerTests
{
    private static readonly Guid Tenant = Guid.NewGuid();
    private static readonly Guid Creator = Guid.NewGuid();

    // 22:30 del 18-nov en Nueva York = 03:30Z del 19; las 08:00 = 13:00Z.
    private static readonly DateTime NightSlot = new(2026, 11, 19, 3, 30, 0, DateTimeKind.Utc);
    private static readonly DateTime MorningOpening = new(2026, 11, 19, 13, 0, 0, DateTimeKind.Utc);

    private sealed class Harness
    {
        public FakeCampaignRepository Campaigns { get; } = new();
        public FakeCampaignRunRepository Runs { get; } = new();
        public FakeCampaignScheduleRepository Schedules { get; } = new();
        public FakeUnitOfWork UnitOfWork { get; } = new();
        public FakeMessageBus Bus { get; } = new();
        public ListLogger<FreeChannelGuard> Log { get; } = new();
        public FreeChannelsMode Mode { get; init; } = FreeChannelsMode.Enforce;
        public FreeChannelLimits? Limits { get; init; }

        public Harness() => TestRunFlow.Route(Bus, Runs, Campaigns, Schedules, UnitOfWork);

        public CampaignSchedule ScheduleAt(CampaignChannel channels, DateTime slot)
        {
            var campaign = Campaign
                .Create(Tenant, Creator, "Reminder", channels, "body", "subj", CampaignPurpose.OfficeUpdate)
                .Value;
            campaign.MarkReady();
            Campaigns.Campaigns.Add(campaign);
            var schedule = CampaignSchedule
                .CreateOneTime(Tenant, campaign.Id, slot, [], createdByUserId: Creator)
                .Value;
            Schedules.Schedules.Add(schedule);
            return schedule;
        }

        public Task<BuildingBlocks.Results.Result<OpenedCampaignRun>> OpenAsync(
            CampaignSchedule schedule,
            DateTime slot
        )
        {
            var lease = ScheduleLease.Take(schedule, DateTime.UtcNow.AddMinutes(2));
            var availability = new CampaignChannelAvailability(
                Options.Create(new CampaignChannelsOptions { Push = new CampaignChannelSwitch { Enabled = true } })
            );
            var opener = new ScheduledRunOpener(
                Campaigns,
                Runs,
                new CampaignAudienceService(
                    new FakeContactRepository(),
                    new FakeContactListRepository(),
                    new FakeCustomerAudienceClient(),
                    new FakeCampaignCustomerAssignmentReader(),
                    Options.Create(new CampaignsVisibilityOptions()),
                    availability
                ),
                NewYorkOfficeZone.Instance,
                Options.Create(new CampaignSchedulerOptions()),
                new FakeCampaignSmsWindowRepository(),
                TestFreeChannelGuard.Create(
                    Runs,
                    mode: Mode,
                    zone: NewYorkOfficeZone.Instance,
                    logger: Log,
                    limits: Limits
                )
            );
            return opener.OpenAsync(schedule, new ScheduledSlot(schedule.Id, slot, lease), Bus, CancellationToken.None);
        }
    }

    [Fact]
    public async Task A_push_slot_at_half_past_ten_at_night_is_deferred_to_eight_in_the_morning()
    {
        var h = new Harness();
        var schedule = h.ScheduleAt(CampaignChannel.Push, NightSlot);

        var result = await h.OpenAsync(schedule, NightSlot);

        Assert.True(result.IsFailure);
        Assert.Equal(CampaignScheduleErrors.InsidePushQuietHours, result.Error);
        Assert.Equal(MorningOpening, schedule.DeferredUntilUtc);
        Assert.Equal(NightSlot, schedule.NextFireAtUtc);
        Assert.Empty(h.Runs.Runs);
    }

    [Fact]
    public async Task An_email_slot_at_night_is_not_deferred()
    {
        var h = new Harness();
        var schedule = h.ScheduleAt(CampaignChannel.Email, NightSlot);

        await h.OpenAsync(schedule, NightSlot);

        Assert.Null(schedule.DeferredUntilUtc);
    }

    [Fact]
    public async Task In_measure_mode_the_night_push_is_not_deferred_and_the_deferral_is_logged()
    {
        var h = new Harness { Mode = FreeChannelsMode.Measure };
        var schedule = h.ScheduleAt(CampaignChannel.Push, NightSlot);

        var result = await h.OpenAsync(schedule, NightSlot);

        Assert.NotEqual(CampaignScheduleErrors.InsidePushQuietHours, result.IsFailure ? result.Error : null);
        Assert.Null(schedule.DeferredUntilUtc);
        Assert.Contains(h.Log.Messages, m => m.Contains("quiet_hours") && m.Contains("Measure"));
    }

    [Fact]
    public async Task The_policy_quiet_hours_decide_until_when_the_slot_waits()
    {
        var policy = TestPolicies.Default(FreeChannelsMode.Enforce);
        policy.ChangePushQuietHours(
            QuietHoursWindow.Create(new TimeOnly(22, 0), new TimeOnly(7, 0)).Value,
            "Earlier mornings",
            Guid.NewGuid(),
            DateTime.UtcNow
        );
        var h = new Harness { Limits = policy.Limits };
        var schedule = h.ScheduleAt(CampaignChannel.Push, NightSlot);

        await h.OpenAsync(schedule, NightSlot);

        // 07:00 en Nueva York = 12:00Z.
        Assert.Equal(new DateTime(2026, 11, 19, 12, 0, 0, DateTimeKind.Utc), schedule.DeferredUntilUtc);
    }

    [Fact]
    public async Task A_push_slot_in_the_morning_is_not_deferred()
    {
        var h = new Harness();
        var schedule = h.ScheduleAt(CampaignChannel.Push, MorningOpening);

        await h.OpenAsync(schedule, MorningOpening);

        Assert.Null(schedule.DeferredUntilUtc);
    }
}
