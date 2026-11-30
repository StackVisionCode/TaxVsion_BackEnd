using BuildingBlocks.Messaging.CampaignsIntegrationEvents;
using BuildingBlocks.Messaging.SubscriptionIntegrationEvents;
using BuildingBlocks.Quotas;
using TaxVision.Campaigns.Application.FreeChannels;
using TaxVision.Campaigns.Application.FreeChannels.Commands;
using TaxVision.Campaigns.Application.FreeChannels.Consumers;
using TaxVision.Campaigns.Domain.Campaigns;
using TaxVision.Campaigns.Domain.ChannelControl;
using TaxVision.Campaigns.Domain.FreeChannels;
using TaxVision.Campaigns.Domain.Runs;
using TaxVision.Campaigns.Tests.Fakes;

namespace TaxVision.Campaigns.Tests.Application;

/// <summary>
/// CMP-014/015: la cuota del mes por canal se reserva al abrir el run (<c>RunId:canal</c>), se confirma al cerrar con
/// los aceptados y se libera al rechazar. Sin doble consumo, con el modo de la política.
/// </summary>
public sealed class FreeChannelQuotaTests
{
    private const string PushKey = FreeChannelEntitlementKeys.PushRecipientsPerPeriod;
    private static readonly Guid Tenant = Guid.NewGuid();
    private static readonly DateTime Noon = TestFreeChannelGuard.Noon;

    // Oficina sin ancla ni zona: el mes UTC.
    private static readonly string Period = UsagePeriod.MonthOf(Noon, null, (string?)null).Key;

    private readonly InMemoryQuotaLedger _ledger = new();

    [Fact]
    public async Task Reserving_500_with_99900_of_100000_used_is_exceeded_with_needed_and_remaining()
    {
        _ledger.Seed(Tenant, PushKey, Period, used: 99_900);
        var quota = TestFreeChannelQuota.Create(_ledger, mode: FreeChannelsMode.Enforce);

        var reserved = await quota.ReserveAsync(Run(CampaignChannel.Push, 500), manual: true, CancellationToken.None);

        Assert.Equal("Campaign.Quota.Exceeded", reserved.Error.Code);
        Assert.Equal("Push", reserved.Error.Params!["channel"]);
        Assert.Equal(500L, reserved.Error.Params["needed"]);
        Assert.Equal(100L, reserved.Error.Params["remaining"]);
        Assert.Equal(0, (await _ledger.GetUsageAsync(Tenant, PushKey, Period)).Reserved);
    }

    [Fact]
    public async Task A_manual_send_over_one_channel_keeps_nothing_reserved_on_the_other()
    {
        _ledger.Seed(Tenant, FreeChannelEntitlementKeys.InAppRecipientsPerPeriod, Period, used: 100_000);
        var quota = TestFreeChannelQuota.Create(_ledger, mode: FreeChannelsMode.Enforce);
        var run = Run(CampaignChannel.Push, 3, CampaignChannel.InApp);

        var reserved = await quota.ReserveAsync(run, manual: true, CancellationToken.None);

        Assert.Equal("InApp", reserved.Error.Params!["channel"]);
        Assert.Equal(0, (await _ledger.GetUsageAsync(Tenant, PushKey, Period)).Reserved);
    }

    [Fact]
    public async Task A_scheduled_run_without_quota_skips_only_that_channel()
    {
        _ledger.Seed(Tenant, PushKey, Period, used: 100_000);
        var quota = TestFreeChannelQuota.Create(_ledger, mode: FreeChannelsMode.Enforce);

        var reserved = await quota.ReserveAsync(
            Run(CampaignChannel.Push, 2, CampaignChannel.InApp),
            manual: false,
            CancellationToken.None
        );

        Assert.Equal([CampaignChannel.Push], reserved.Value.Exceeded);
        Assert.Equal(
            2,
            (await _ledger.GetUsageAsync(Tenant, FreeChannelEntitlementKeys.InAppRecipientsPerPeriod, Period)).Reserved
        );
    }

    [Fact]
    public async Task Closing_with_8_of_10_accepted_adds_8_to_used_and_frees_the_rest()
    {
        var quota = TestFreeChannelQuota.Create(_ledger);
        var run = Run(CampaignChannel.Push, 10);
        await quota.ReserveAsync(run, manual: true, CancellationToken.None);

        await quota.CommitAsync(Tenant, run.Id, Accepted(CampaignChannel.Push, 8), CancellationToken.None);

        var usage = await _ledger.GetUsageAsync(Tenant, PushKey, Period);
        Assert.Equal((8, 0), (usage.Used, usage.Reserved));
    }

    [Fact]
    public async Task A_redelivered_close_does_not_consume_twice()
    {
        var runs = new FakeCampaignRunRepository();
        var quota = TestFreeChannelQuota.Create(_ledger);
        var run = Run(CampaignChannel.Push, 10);
        await quota.ReserveAsync(run, manual: true, CancellationToken.None);
        AcceptAll(run, 8);
        runs.Runs.Add(run);

        await CloseAsync(runs, quota, run);
        await CloseAsync(runs, quota, run);

        var usage = await _ledger.GetUsageAsync(Tenant, PushKey, Period);
        Assert.Equal((8, 0), (usage.Used, usage.Reserved));
    }

    [Fact]
    public async Task A_rejected_run_releases_its_reservation()
    {
        var quota = TestFreeChannelQuota.Create(_ledger);
        var run = Run(CampaignChannel.Push, 10);
        await quota.ReserveAsync(run, manual: true, CancellationToken.None);

        await ReleaseFreeChannelQuotaHandler.Handle(
            new ReleaseFreeChannelQuotaCommand(Tenant, run.Id),
            quota,
            new FakeMessageBus(),
            CancellationToken.None
        );

        var usage = await _ledger.GetUsageAsync(Tenant, PushKey, Period);
        Assert.Equal((0, 0), (usage.Used, usage.Reserved));
        Assert.Equal(
            QuotaReservationStatus.Released,
            _ledger.StatusOf(Tenant, PushKey, FreeChannelQuota.OperationIdFor(run.Id, CampaignChannel.Push))
        );
    }

    [Fact]
    public async Task Measure_mode_reserves_over_the_limit_and_records_what_it_would_have_denied()
    {
        _ledger.Seed(Tenant, PushKey, Period, used: 99_900);
        var log = new ListLogger<FreeChannelQuota>();
        var quota = TestFreeChannelQuota.Create(_ledger, mode: FreeChannelsMode.Measure, logger: log);

        var reserved = await quota.ReserveAsync(Run(CampaignChannel.Push, 500), manual: true, CancellationToken.None);

        Assert.True(reserved.IsSuccess);
        Assert.Empty(reserved.Value.Exceeded);
        Assert.Equal(500, (await _ledger.GetUsageAsync(Tenant, PushKey, Period)).Reserved);
        Assert.Contains(log.Messages, message => message.Contains("Measure", StringComparison.Ordinal));
    }

    [Fact]
    public async Task The_month_restarts_on_the_anchor_day()
    {
        var anchor = new DateTime(2026, 10, 15, 0, 0, 0, DateTimeKind.Utc);
        var entitlements = FreeChannelEntitlements.Platform with { PeriodAnchorUtc = anchor };
        var clock = new FixedClock(new DateTime(2026, 11, 14, 23, 0, 0, DateTimeKind.Utc));
        var quota = TestFreeChannelQuota.Create(_ledger, entitlements, clock: clock);
        await quota.ReserveAsync(Run(CampaignChannel.Push, 4), manual: true, CancellationToken.None);

        clock.UtcNow = new DateTime(2026, 11, 15, 1, 0, 0, DateTimeKind.Utc);
        var status = await quota.StatusAsync(Tenant, CampaignChannel.Push, CancellationToken.None);

        Assert.Equal(4, (await _ledger.GetUsageAsync(Tenant, PushKey, "2026-10-15")).Reserved);
        Assert.Equal(0, status.Used);
        Assert.Equal(new DateTime(2026, 12, 15, 0, 0, 0, DateTimeKind.Utc), status.PeriodEndUtc);
    }

    [Fact]
    public async Task Crossing_80_percent_publishes_the_usage_and_warns_the_office_admins_once()
    {
        _ledger.Seed(Tenant, PushKey, Period, used: 79_990);
        var quota = TestFreeChannelQuota.Create(_ledger, mode: FreeChannelsMode.Enforce);

        var reserved = await quota.ReserveAsync(Run(CampaignChannel.Push, 20), manual: true, CancellationToken.None);

        var summary = reserved.Value.Messages.Now.OfType<TenantUsageSummaryChangedIntegrationEvent>().Single();
        Assert.Equal((PushKey, 79_990L, 20L, Period), (summary.Key, summary.Used, summary.Reserved, summary.PeriodKey));
        var notice = reserved
            .Value.Messages.Now.OfType<CampaignChannelQuotaThresholdReachedIntegrationEvent>()
            .Single();
        Assert.Equal(("Push", 80, 100_000L), (notice.Channel, notice.ThresholdPercent, notice.Limit));
        Assert.Equal(Tenant, notice.TenantId);
    }

    [Fact]
    public async Task Another_change_within_five_minutes_is_published_later_once()
    {
        var quota = TestFreeChannelQuota.Create(_ledger);
        var first = await quota.ReserveAsync(Run(CampaignChannel.Push, 1), manual: true, CancellationToken.None);

        var second = await quota.ReserveAsync(Run(CampaignChannel.Push, 1), manual: true, CancellationToken.None);
        var third = await quota.ReserveAsync(Run(CampaignChannel.Push, 1), manual: true, CancellationToken.None);

        Assert.Single(first.Value.Messages.Now.OfType<TenantUsageSummaryChangedIntegrationEvent>());
        Assert.Empty(second.Value.Messages.Now);
        var later = Assert.Single(second.Value.Messages.Later);
        Assert.IsType<PublishFreeChannelUsageSummaryCommand>(later.Message);
        Assert.Equal(new DateTimeOffset(Noon.AddMinutes(5), TimeSpan.Zero), later.At);
        Assert.Empty(third.Value.Messages.Later);
    }

    [Fact]
    public async Task Measure_mode_publishes_the_usage_but_warns_nobody()
    {
        _ledger.Seed(Tenant, PushKey, Period, used: 99_990);
        var quota = TestFreeChannelQuota.Create(_ledger, mode: FreeChannelsMode.Measure);

        var reserved = await quota.ReserveAsync(Run(CampaignChannel.Push, 20), manual: true, CancellationToken.None);

        Assert.Single(reserved.Value.Messages.Now.OfType<TenantUsageSummaryChangedIntegrationEvent>());
        Assert.Empty(reserved.Value.Messages.Now.OfType<CampaignChannelQuotaThresholdReachedIntegrationEvent>());
    }

    /// <summary>Una reserva sin cierre (run atascado en Created) vence pasado el barrido de runs: 48 h + 24 h.</summary>
    [Fact]
    public async Task A_reservation_expires_after_the_run_sweep_window()
    {
        var quota = TestFreeChannelQuota.Create(_ledger);
        var run = Run(CampaignChannel.Push, 2);

        await quota.ReserveAsync(run, manual: true, CancellationToken.None);

        Assert.Equal(
            Noon.AddHours(72),
            _ledger.ExpiresAtOf(Tenant, PushKey, FreeChannelQuota.OperationIdFor(run.Id, CampaignChannel.Push))
        );
    }

    /// <summary>Republicación: el contador vivo del mes de cada canal con uso, sin regular; sin uso no sale nada.</summary>
    [Fact]
    public async Task Republishing_sends_the_live_counter_of_each_channel_with_usage()
    {
        _ledger.Seed(Tenant, PushKey, Period, used: 10);
        var bus = new FakeMessageBus();
        var throttle = new FreeChannelUsageThrottle(new FixedClock(Noon));
        throttle.TryPublishNow(Tenant, PushKey, Period, crossedThreshold: false);

        await RepublishFreeChannelUsageHandler.Handle(
            new RepublishFreeChannelUsageCommand(Tenant),
            TestFreeChannelQuota.Create(_ledger, throttle: throttle),
            bus,
            CancellationToken.None
        );

        var summary = Assert.Single(bus.OfType<TenantUsageSummaryChangedIntegrationEvent>());
        Assert.Equal((PushKey, 10L, Period), (summary.Key, summary.Used, summary.PeriodKey));
        Assert.Equal(new DateTime(2026, 12, 1, 0, 0, 0, DateTimeKind.Utc), summary.PeriodEndUtc);
    }

    [Theory]
    [InlineData(79_999L, null)]
    [InlineData(80_000L, CampaignChannelState.ApproachingLimit)]
    [InlineData(100_000L, CampaignChannelState.LimitReached)]
    public async Task The_status_shows_used_limit_reset_and_the_derived_state(long used, CampaignChannelState? state)
    {
        _ledger.Seed(Tenant, PushKey, Period, used);
        var quota = TestFreeChannelQuota.Create(_ledger);

        var status = await quota.StatusAsync(Tenant, CampaignChannel.Push, CancellationToken.None);

        Assert.Equal((used, 100_000L), (status.Used, status.Limit));
        Assert.Equal(new DateTime(2026, 12, 1, 0, 0, 0, DateTimeKind.Utc), status.PeriodEndUtc);
        Assert.Equal(state, status.DerivedState);
    }

    private static CampaignRun Run(CampaignChannel channel, int count, CampaignChannel? also = null)
    {
        var units = Enumerable
            .Range(0, count)
            .Select(i => new RunRecipientDraft($"c-{i}", channel, null, null))
            .ToList();
        if (also is { } other)
            units.AddRange(Enumerable.Range(0, count).Select(i => new RunRecipientDraft($"c-{i}", other, null, null)));
        return CampaignRun.Start(Tenant, Guid.NewGuid(), Guid.NewGuid(), "Manual", units).Value;
    }

    private static Dictionary<CampaignChannel, int> Accepted(CampaignChannel channel, int count) =>
        new() { [channel] = count };

    // Despacha todo y acepta las primeras: el resto falla (token inválido).
    private static void AcceptAll(CampaignRun run, int accepted)
    {
        run.MarkFundsReserved();
        var index = 0;
        foreach (var unit in run.Recipients.ToList())
        {
            run.MarkDispatched(unit.Id);
            run.ApplyResult(
                unit.DispatchId,
                index++ < accepted ? DispatchOutcome.Accepted : DispatchOutcome.Failed,
                null,
                index <= accepted ? null : "token_invalid"
            );
        }
    }

    private static Task CloseAsync(FakeCampaignRunRepository runs, FreeChannelQuota quota, CampaignRun run) =>
        CommitFreeChannelQuotaOnRunCompletedConsumer.Handle(
            new CampaignRunCompletedIntegrationEvent
            {
                TenantId = run.TenantId,
                CampaignId = run.CampaignId,
                RunId = run.Id,
                TerminalStatus = run.Status.ToString(),
                RecipientCount = run.RecipientCount,
                Delivered = run.CounterDelivered,
                Accepted = run.CounterAccepted,
                Failed = run.CounterFailed,
                Skipped = run.CounterSkipped,
                Unknown = run.CounterUnknown,
            },
            runs,
            quota,
            new FakeMessageBus(),
            new FakeCorrelationContext(),
            CancellationToken.None
        );
}
