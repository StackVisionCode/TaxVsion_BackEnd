using BuildingBlocks.Results;
using TaxVision.Campaigns.Application.FreeChannels;
using TaxVision.Campaigns.Application.Runs.Commands;
using TaxVision.Campaigns.Domain.Campaigns;
using TaxVision.Campaigns.Domain.ChannelControl;
using TaxVision.Campaigns.Domain.FreeChannels;
using TaxVision.Campaigns.Domain.Runs;
using TaxVision.Campaigns.Tests.Fakes;

namespace TaxVision.Campaigns.Tests.Application;

/// <summary>
/// CMP-016/017/019: al abrir un run con Push o In-App se aplican el estado del canal, las horas silenciosas, la
/// concurrencia por oficina y el tope por destinatario. En <c>Measure</c> se registra y el run sale igual.
/// </summary>
public sealed class OpenCampaignRunHandlerTests
{
    private static readonly Guid Tenant = Guid.NewGuid();
    private static readonly Guid Actor = Guid.NewGuid();
    private static readonly DateTime Noon = TestFreeChannelGuard.Noon;

    private sealed class Harness
    {
        public FakeCampaignRunRepository Runs { get; } = new();
        public FakeCampaignScheduleRepository Schedules { get; } = new();
        public FakeCampaignChannelControlRepository Controls { get; } = new();
        public FakeUnitOfWork UnitOfWork { get; } = new();
        public ListLogger<FreeChannelGuard> Log { get; } = new();
        public FreeChannelsMode Mode { get; init; } = FreeChannelsMode.Enforce;
        public FreeChannelLimits? Limits { get; init; }
        public DateTime Now { get; init; } = Noon;
        public bool PushEnabled { get; init; } = true;
        public bool InAppEnabled { get; init; } = true;
        public TaxVision.Campaigns.Application.Scheduling.Abstractions.IOfficeTimeZone Zone { get; init; } =
            UnknownOfficeZone.Instance;
        public InMemoryQuotaLedger Ledger { get; } = new();
        public FreeChannelEntitlements Entitlements { get; init; } = FreeChannelEntitlements.Platform;
        public FakeMessageBus Bus { get; } = new();

        public Task<Result<OpenedCampaignRun>> OpenAsync(params RunRecipientDraft[] units) =>
            OpenAsync(slot: null, units);

        public Task<Result<OpenedCampaignRun>> OpenAsync(ScheduledSlot? slot, params RunRecipientDraft[] units) =>
            OpenCampaignRunHandler.Handle(
                new OpenCampaignRunCommand(
                    Tenant,
                    Guid.NewGuid(),
                    Actor,
                    slot is null ? "Manual" : "Scheduled",
                    units,
                    slot
                ),
                Runs,
                Schedules,
                UnitOfWork,
                Zone,
                TestFreeChannelGuard.Create(
                    Runs,
                    Controls,
                    Mode,
                    Zone,
                    new FixedClock(Now),
                    Log,
                    PushEnabled,
                    Limits,
                    InAppEnabled,
                    entitlements: Entitlements,
                    quota: TestFreeChannelQuota.Create(Ledger, Entitlements, Mode, new FixedClock(Now), Zone)
                ),
                Bus,
                CancellationToken.None
            );
    }

    private static RunRecipientDraft Push(string customer) => new(customer, CampaignChannel.Push, null, null);

    private static RunRecipientDraft InApp(string customer) => new(customer, CampaignChannel.InApp, null, null);

    private static RunRecipientDraft Email(string address) => new(address, CampaignChannel.Email, address, null);

    [Fact]
    public async Task A_third_open_push_run_in_the_office_is_rejected()
    {
        var h = new Harness();
        h.Runs.Runs.Add(FreeChannelRuns.Open(Tenant, "c-1", CampaignChannel.Push));
        h.Runs.Runs.Add(FreeChannelRuns.Open(Tenant, "c-2", CampaignChannel.InApp));

        var third = await h.OpenAsync(Push("c-3"));

        Assert.True(third.IsFailure);
        Assert.Equal(CampaignErrors.ConcurrencyExceeded, third.Error);
        Assert.Equal("Campaign.Concurrency.Exceeded", third.Error.Code);
        Assert.Equal(2, third.Error.Params!["max"]);
        Assert.Equal(2, h.Runs.Runs.Count);
        Assert.Equal(1, h.Runs.OpeningLocks);
    }

    /// <summary>CMP-018: la concurrencia sale de la foto de derechos; una excepción de 3 deja abrir el tercero.</summary>
    [Fact]
    public async Task An_office_with_an_exception_of_three_open_runs_can_open_the_third()
    {
        var h = new Harness { Entitlements = FreeChannelEntitlements.Platform with { MaxConcurrentRuns = 3 } };
        h.Runs.Runs.Add(FreeChannelRuns.Open(Tenant, "c-1", CampaignChannel.Push));
        h.Runs.Runs.Add(FreeChannelRuns.Open(Tenant, "c-2", CampaignChannel.InApp));

        var third = await h.OpenAsync(Push("c-3"));
        var fourth = await h.OpenAsync(Push("c-4"));

        Assert.True(third.IsSuccess);
        Assert.Equal(3, fourth.Error.Params!["max"]);
    }

    /// <summary>CMP-015: un envío manual sin cuota Push se rechaza entero y no deja run ni reserva.</summary>
    [Fact]
    public async Task A_manual_send_without_push_quota_is_rejected_without_opening_a_run()
    {
        var h = new Harness { Entitlements = FreeChannelEntitlements.Platform with { PushRecipients = 1 } };

        var opened = await h.OpenAsync(Push("c-1"), Push("c-2"), Email("ana@x.com"));

        Assert.Equal("Campaign.Quota.Exceeded", opened.Error.Code);
        Assert.Equal((2L, 1L), ((long)opened.Error.Params!["needed"]!, (long)opened.Error.Params["remaining"]!));
        Assert.Empty(h.Runs.Runs);
        Assert.Equal(0, h.UnitOfWork.SaveChangesCallCount);
    }

    /// <summary>CMP-014: la apertura reserva las unidades Push que salen y publica el uso después de guardar.</summary>
    [Fact]
    public async Task Opening_reserves_the_push_units_with_the_run_and_publishes_the_usage()
    {
        var h = new Harness();

        var opened = await h.OpenAsync(Push("c-1"), Push("c-2"), Email("ana@x.com"));

        var usage = await h.Ledger.GetUsageAsync(
            Tenant,
            FreeChannelEntitlementKeys.PushRecipientsPerPeriod,
            BuildingBlocks.Quotas.UsagePeriod.MonthOf(Noon, null, (string?)null).Key
        );
        Assert.True(opened.IsSuccess);
        Assert.Equal(2, usage.Reserved);
        Assert.Single(
            h.Bus.OfType<BuildingBlocks.Messaging.SubscriptionIntegrationEvents.TenantUsageSummaryChangedIntegrationEvent>()
        );
    }

    [Fact]
    public async Task Open_runs_of_other_offices_or_email_only_do_not_count()
    {
        var h = new Harness();
        h.Runs.Runs.Add(FreeChannelRuns.Open(Guid.NewGuid(), "c-1", CampaignChannel.Push));
        h.Runs.Runs.Add(FreeChannelRuns.Open(Guid.NewGuid(), "c-2", CampaignChannel.Push));
        h.Runs.Runs.Add(FreeChannelRuns.Open(Tenant, "ana@x.com", CampaignChannel.Email));
        h.Runs.Runs.Add(FreeChannelRuns.Open(Tenant, "c-3", CampaignChannel.Push));

        var opened = await h.OpenAsync(Push("c-4"));

        Assert.True(opened.IsSuccess);
    }

    [Fact]
    public async Task An_email_run_is_not_limited_by_the_free_channel_concurrency()
    {
        var h = new Harness();
        h.Runs.Runs.Add(FreeChannelRuns.Open(Tenant, "c-1", CampaignChannel.Push));
        h.Runs.Runs.Add(FreeChannelRuns.Open(Tenant, "c-2", CampaignChannel.Push));

        var email = await h.OpenAsync(Email("ana@x.com"));

        Assert.True(email.IsSuccess);
        Assert.Equal(0, h.Runs.OpeningLocks);
    }

    [Fact]
    public async Task In_measure_mode_the_third_run_opens_and_the_rejection_is_logged()
    {
        var h = new Harness { Mode = FreeChannelsMode.Measure };
        h.Runs.Runs.Add(FreeChannelRuns.Open(Tenant, "c-1", CampaignChannel.Push));
        h.Runs.Runs.Add(FreeChannelRuns.Open(Tenant, "c-2", CampaignChannel.Push));

        var third = await h.OpenAsync(Push("c-3"));

        Assert.True(third.IsSuccess);
        Assert.Contains(h.Log.Messages, m => m.Contains("concurrency") && m.Contains("Measure"));
    }

    [Fact]
    public async Task A_client_with_three_pushes_in_seven_days_is_skipped_and_the_others_still_go()
    {
        var h = new Harness();
        foreach (var daysAgo in new[] { 2, 3, 4 })
            h.Runs.Runs.Add(FreeChannelRuns.Closed(Tenant, "c-1", Noon.AddDays(-daysAgo), CampaignChannel.Push));

        var opened = await h.OpenAsync(Push("c-1"), Push("c-2"));

        Assert.True(opened.IsSuccess);
        var run = h.Runs.Runs[^1];
        var capped = run.Recipients.Single(r => r.ContactRef == "c-1");
        Assert.Equal(DispatchState.Skipped, capped.State);
        Assert.Equal("frequency_cap", capped.Reason);
        Assert.Equal(DispatchState.Pending, run.Recipients.Single(r => r.ContactRef == "c-2").State);
        Assert.Equal(CampaignRunStatus.Created, run.Status);
    }

    [Fact]
    public async Task Pushes_older_than_seven_days_and_other_offices_do_not_count()
    {
        var h = new Harness();
        h.Runs.Runs.Add(FreeChannelRuns.Closed(Tenant, "c-1", Noon.AddDays(-8), CampaignChannel.Push));
        h.Runs.Runs.Add(FreeChannelRuns.Closed(Tenant, "c-1", Noon.AddDays(-9), CampaignChannel.Push));
        h.Runs.Runs.Add(FreeChannelRuns.Closed(Tenant, "c-1", Noon.AddDays(-10), CampaignChannel.Push));
        h.Runs.Runs.Add(FreeChannelRuns.Closed(Guid.NewGuid(), "c-1", Noon.AddHours(-1), CampaignChannel.Push));

        await h.OpenAsync(Push("c-1"));

        Assert.Equal(DispatchState.Pending, h.Runs.Runs[^1].Recipients.Single().State);
    }

    [Fact]
    public async Task One_push_today_caps_the_day_and_in_app_allows_two()
    {
        var h = new Harness();
        h.Runs.Runs.Add(FreeChannelRuns.Closed(Tenant, "c-1", Noon.AddHours(-2), CampaignChannel.Push));
        h.Runs.Runs.Add(FreeChannelRuns.Closed(Tenant, "c-1", Noon.AddHours(-2), CampaignChannel.InApp));

        await h.OpenAsync(Push("c-1"), InApp("c-1"));

        var run = h.Runs.Runs[^1];
        Assert.Equal("frequency_cap", run.Recipients.Single(r => r.Channel == CampaignChannel.Push).Reason);
        Assert.Equal(DispatchState.Pending, run.Recipients.Single(r => r.Channel == CampaignChannel.InApp).State);
    }

    [Fact]
    public async Task In_measure_mode_the_capped_client_still_goes_and_the_cap_is_logged()
    {
        var h = new Harness { Mode = FreeChannelsMode.Measure };
        h.Runs.Runs.Add(FreeChannelRuns.Closed(Tenant, "c-1", Noon.AddHours(-2), CampaignChannel.Push));

        await h.OpenAsync(Push("c-1"));

        Assert.Equal(DispatchState.Pending, h.Runs.Runs[^1].Recipients.Single().State);
        Assert.Contains(h.Log.Messages, m => m.Contains("frequency_cap") && m.Contains("Measure"));
    }

    [Fact]
    public async Task A_manual_push_at_night_in_the_office_zone_is_rejected_with_the_opening_time()
    {
        // 22:30 del 18-nov en Nueva York = 03:30Z del 19; abre a las 08:00 = 13:00Z.
        var h = new Harness
        {
            Zone = NewYorkOfficeZone.Instance,
            Now = new DateTime(2026, 11, 19, 3, 30, 0, DateTimeKind.Utc),
        };

        var result = await h.OpenAsync(Push("c-1"), Email("ana@x.com"));

        Assert.True(result.IsFailure);
        Assert.Equal("Campaign.Push.QuietHours", result.Error.Code);
        Assert.Equal(new DateTime(2026, 11, 19, 13, 0, 0, DateTimeKind.Utc), result.Error.Params!["opensAtUtc"]);
        Assert.Empty(h.Runs.Runs);
    }

    [Fact]
    public async Task In_measure_mode_a_night_push_opens_and_the_quiet_hours_are_logged()
    {
        var h = new Harness
        {
            Mode = FreeChannelsMode.Measure,
            Zone = NewYorkOfficeZone.Instance,
            Now = new DateTime(2026, 11, 19, 3, 30, 0, DateTimeKind.Utc),
        };

        var result = await h.OpenAsync(Push("c-1"));

        Assert.True(result.IsSuccess);
        Assert.Contains(h.Log.Messages, m => m.Contains("quiet_hours") && m.Contains("Measure"));
    }

    // La política de plataforma manda: con Push 2 al día, el segundo de hoy sale.
    [Fact]
    public async Task A_policy_with_two_pushes_a_day_lets_the_second_push_of_today_through()
    {
        var policy = TestPolicies.Default(FreeChannelsMode.Enforce);
        policy.ChangePushFrequencyCap(FrequencyCap.Create(2, 5).Value, "Season", Actor, Noon);
        var h = new Harness { Limits = policy.Limits };
        h.Runs.Runs.Add(FreeChannelRuns.Closed(Tenant, "c-1", Noon.AddHours(-2), CampaignChannel.Push));

        await h.OpenAsync(Push("c-1"));

        Assert.Equal(DispatchState.Pending, h.Runs.Runs[^1].Recipients.Single().State);
    }

    [Fact]
    public async Task A_policy_with_other_quiet_hours_moves_the_night_window()
    {
        var policy = TestPolicies.Default(FreeChannelsMode.Enforce);
        policy.ChangePushQuietHours(
            QuietHoursWindow.Create(new TimeOnly(23, 0), new TimeOnly(7, 0)).Value,
            "Later evenings",
            Actor,
            Noon
        );
        // 22:30 en Nueva York: fuera de 23:00–07:00.
        var h = new Harness
        {
            Limits = policy.Limits,
            Zone = NewYorkOfficeZone.Instance,
            Now = new DateTime(2026, 11, 19, 3, 30, 0, DateTimeKind.Utc),
        };

        var result = await h.OpenAsync(Push("c-1"));

        Assert.True(result.IsSuccess);
    }

    [Fact]
    public async Task In_app_has_no_quiet_hours()
    {
        var h = new Harness
        {
            Zone = NewYorkOfficeZone.Instance,
            Now = new DateTime(2026, 11, 19, 3, 30, 0, DateTimeKind.Utc),
        };

        var result = await h.OpenAsync(InApp("c-1"));

        Assert.True(result.IsSuccess);
    }

    [Fact]
    public async Task A_manual_send_on_a_disabled_channel_is_rejected_even_when_measuring()
    {
        var h = new Harness { Mode = FreeChannelsMode.Measure };
        var control = CampaignChannelControl.Open(Tenant, CampaignChannel.Push, Noon).Value;
        control.DisableAdministratively(
            ChannelControlReason.Create("complaint", null).Value,
            ChannelControlActor.PlatformAdmin(Guid.NewGuid()),
            Noon
        );
        h.Controls.Controls.Add(control);

        var result = await h.OpenAsync(Push("c-1"));

        Assert.True(result.IsFailure);
        Assert.Equal("Campaign.Channel.Blocked", result.Error.Code);
        Assert.Equal("Push", result.Error.Params!["channel"]);
        Assert.Equal("AdministrativelyDisabled", result.Error.Params["state"]);
    }

    [Fact]
    public async Task Two_in_app_notices_today_cap_the_client_for_in_app()
    {
        var h = new Harness();
        h.Runs.Runs.Add(FreeChannelRuns.Closed(Tenant, "c-1", Noon.AddHours(-3), CampaignChannel.InApp));
        h.Runs.Runs.Add(FreeChannelRuns.Closed(Tenant, "c-1", Noon.AddHours(-1), CampaignChannel.InApp));

        await h.OpenAsync(InApp("c-1"), InApp("c-2"));

        var run = h.Runs.Runs[^1];
        Assert.Equal("frequency_cap", run.Recipients.Single(r => r.ContactRef == "c-1").Reason);
        Assert.Equal(DispatchState.Pending, run.Recipients.Single(r => r.ContactRef == "c-2").State);
    }

    [Fact]
    public async Task A_manual_in_app_send_on_a_suspended_channel_is_rejected()
    {
        var h = new Harness();
        var control = CampaignChannelControl.Open(Tenant, CampaignChannel.InApp, Noon).Value;
        control.DisableAdministratively(
            ChannelControlReason.Create("complaint", null).Value,
            ChannelControlActor.PlatformAdmin(Guid.NewGuid()),
            Noon
        );
        h.Controls.Controls.Add(control);

        var result = await h.OpenAsync(InApp("c-1"), Email("ana@x.com"));

        Assert.Equal("Campaign.Channel.Blocked", result.Error.Code);
        Assert.Equal("InApp", result.Error.Params!["channel"]);
    }

    [Fact]
    public async Task A_scheduled_run_on_a_throttled_channel_skips_only_that_channel()
    {
        var h = new Harness();
        var control = CampaignChannelControl.Open(Tenant, CampaignChannel.Push, Noon).Value;
        control.ApplyInvalidTokenSignal(Guid.NewGuid(), Noon.AddHours(-1));
        h.Controls.Controls.Add(control);
        var schedule = TaxVision
            .Campaigns.Domain.Scheduling.CampaignSchedule.CreateOneTime(Tenant, Guid.NewGuid(), Noon, [])
            .Value;
        h.Schedules.Schedules.Add(schedule);
        var lease = ScheduleLease.Take(schedule, Noon.AddMinutes(2));

        var result = await h.OpenAsync(new ScheduledSlot(schedule.Id, Noon, lease), Push("c-1"), Email("ana@x.com"));

        Assert.True(result.IsSuccess);
        var run = h.Runs.Runs[^1];
        Assert.Equal("channel_blocked", run.Recipients.Single(r => r.Channel == CampaignChannel.Push).Reason);
        Assert.Equal(DispatchState.Pending, run.Recipients.Single(r => r.Channel == CampaignChannel.Email).State);
    }

    [Fact]
    public async Task A_manual_send_with_in_app_switched_off_is_rejected()
    {
        var h = new Harness { InAppEnabled = false };

        var result = await h.OpenAsync(Email("ana@x.com"), InApp("c-1"));

        Assert.Equal("Campaign.Channel.Disabled", result.Error.Code);
        Assert.Equal("InApp", result.Error.Params!["channel"]);
        Assert.Empty(h.Runs.Runs);
    }

    [Fact]
    public async Task A_manual_send_with_push_switched_off_is_rejected_even_if_its_units_are_skipped()
    {
        var h = new Harness { PushEnabled = false };

        var result = await h.OpenAsync(
            Email("ana@x.com"),
            new RunRecipientDraft("c-1", CampaignChannel.Push, null, null, SkipReason: "no_customer_account")
        );

        Assert.Equal("Campaign.Channel.Disabled", result.Error.Code);
        Assert.Equal("Push", result.Error.Params!["channel"]);
        Assert.Empty(h.Runs.Runs);
    }

    [Fact]
    public async Task A_scheduled_run_leaves_out_the_units_of_a_switched_off_channel()
    {
        var h = new Harness { PushEnabled = false, InAppEnabled = false };
        var schedule = TaxVision
            .Campaigns.Domain.Scheduling.CampaignSchedule.CreateOneTime(Tenant, Guid.NewGuid(), Noon, [])
            .Value;
        h.Schedules.Schedules.Add(schedule);
        var lease = ScheduleLease.Take(schedule, Noon.AddMinutes(2));

        var result = await h.OpenAsync(
            new ScheduledSlot(schedule.Id, Noon, lease),
            Push("c-1"),
            InApp("c-1"),
            Email("ana@x.com")
        );

        Assert.True(result.IsSuccess);
        var unit = Assert.Single(h.Runs.Runs[^1].Recipients);
        Assert.Equal(CampaignChannel.Email, unit.Channel);
    }
}
