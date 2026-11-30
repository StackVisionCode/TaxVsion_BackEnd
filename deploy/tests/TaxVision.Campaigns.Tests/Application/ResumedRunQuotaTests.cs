using BuildingBlocks.Quotas;
using Microsoft.Extensions.Logging.Abstractions;
using TaxVision.Campaigns.Application.FreeChannels;
using TaxVision.Campaigns.Application.Runs.Commands;
using TaxVision.Campaigns.Domain.Campaigns;
using TaxVision.Campaigns.Domain.FreeChannels;
using TaxVision.Campaigns.Domain.Runs;
using TaxVision.Campaigns.Tests.Fakes;

namespace TaxVision.Campaigns.Tests.Application;

/// <summary>
/// CMP-014/015: un run que quedó en <c>Created</c> y se retoma después de vencida su reserva vuelve a reservar con el
/// mismo <c>OperationId</c> antes de despachar. Sin cuota: manual → <c>Campaign.Quota.Exceeded</c> y el run se rechaza;
/// agendado → ese canal queda <c>Skipped(quota_exceeded)</c>. En <c>Measure</c> se registra y sale igual.
/// </summary>
public sealed class ResumedRunQuotaTests
{
    private const string PushKey = FreeChannelEntitlementKeys.PushRecipientsPerPeriod;
    private static readonly Guid Tenant = Guid.NewGuid();
    private static readonly string Period = UsagePeriod.MonthOf(TestFreeChannelGuard.Noon, null, (string?)null).Key;

    private readonly InMemoryQuotaLedger _ledger = new();
    private readonly FakeCampaignRunRepository _runs = new();
    private readonly FakeCampaignRepository _campaigns = new();
    private readonly FakeMessageBus _bus = new();
    private readonly Campaign _campaign;

    public ResumedRunQuotaTests()
    {
        _campaign = Campaign
            .Create(
                Tenant,
                Guid.NewGuid(),
                "Reminder",
                CampaignChannel.Email | CampaignChannel.Push,
                "body",
                "subj",
                CampaignPurpose.OfficeUpdate
            )
            .Value;
        _campaign.MarkReady();
        _campaigns.Campaigns.Add(_campaign);
    }

    [Fact]
    public async Task A_resumed_manual_run_without_quota_is_rejected_and_sends_nothing()
    {
        var run = await StuckRunAsync(scheduled: false);
        _ledger.Seed(Tenant, PushKey, Period, used: 100_000);

        var result = await ResumeAsync(run, FreeChannelsMode.Enforce);

        Assert.Equal("Campaign.Quota.Exceeded", result.Error.Code);
        Assert.Equal(CampaignRunStatus.Rejected, run.Status);
        Assert.Empty(
            _bus.OfType<BuildingBlocks.Messaging.CampaignsIntegrationEvents.CampaignDispatchRequestedIntegrationEvent>()
        );
        Assert.Single(_bus.OfType<ReleaseCampaignRunReservationCommand>());
    }

    [Fact]
    public async Task A_resumed_scheduled_run_without_quota_skips_the_push_and_sends_the_email()
    {
        var run = await StuckRunAsync(scheduled: true);
        _ledger.Seed(Tenant, PushKey, Period, used: 100_000);

        var result = await ResumeAsync(run, FreeChannelsMode.Enforce);

        Assert.True(result.IsSuccess, result.IsFailure ? result.Error.Code : null);
        var push = run.Recipients.Single(unit => unit.Channel == CampaignChannel.Push);
        Assert.Equal((DispatchState.Skipped, "quota_exceeded"), (push.State, push.Reason));
        var dispatch = Assert.Single(
            _bus.OfType<BuildingBlocks.Messaging.CampaignsIntegrationEvents.CampaignDispatchRequestedIntegrationEvent>()
        );
        Assert.Equal("Email", dispatch.Channel);
    }

    [Fact]
    public async Task A_resumed_run_with_room_reserves_again_with_the_same_operation()
    {
        var run = await StuckRunAsync(scheduled: false);

        var result = await ResumeAsync(run, FreeChannelsMode.Enforce);

        Assert.True(result.IsSuccess);
        Assert.Equal(1, (await _ledger.GetUsageAsync(Tenant, PushKey, Period)).Reserved);
        Assert.Equal(
            QuotaReservationStatus.Reserved,
            _ledger.StatusOf(Tenant, PushKey, FreeChannelQuota.OperationIdFor(run.Id, CampaignChannel.Push))
        );
    }

    [Fact]
    public async Task While_limits_are_measured_a_resumed_run_goes_out_over_the_quota()
    {
        var run = await StuckRunAsync(scheduled: false);
        _ledger.Seed(Tenant, PushKey, Period, used: 100_000);

        var result = await ResumeAsync(run, FreeChannelsMode.Measure);

        Assert.True(result.IsSuccess);
        Assert.Equal(
            2,
            _bus.OfType<BuildingBlocks.Messaging.CampaignsIntegrationEvents.CampaignDispatchRequestedIntegrationEvent>()
                .Count()
        );
    }

    [Fact]
    public async Task A_fresh_run_whose_reservation_is_alive_publishes_no_extra_usage()
    {
        var quota = TestFreeChannelQuota.Create(_ledger, mode: FreeChannelsMode.Enforce);
        var run = Run(scheduled: false);
        _runs.Runs.Add(run);
        await quota.ReserveAsync(run, manual: true, CancellationToken.None);

        var result = await ResumeAsync(run, FreeChannelsMode.Enforce);

        Assert.True(result.IsSuccess);
        Assert.Equal(1, (await _ledger.GetUsageAsync(Tenant, PushKey, Period)).Reserved);
        Assert.Empty(
            _bus.OfType<BuildingBlocks.Messaging.SubscriptionIntegrationEvents.TenantUsageSummaryChangedIntegrationEvent>()
        );
    }

    // Run en Created cuya reserva ya venció (el barrido la liberó).
    private async Task<CampaignRun> StuckRunAsync(bool scheduled)
    {
        var run = Run(scheduled);
        _runs.Runs.Add(run);
        var quota = TestFreeChannelQuota.Create(_ledger);
        await quota.ReserveAsync(run, manual: !scheduled, CancellationToken.None);
        await _ledger.ReleaseAsync(Tenant, PushKey, FreeChannelQuota.OperationIdFor(run.Id, CampaignChannel.Push));
        return run;
    }

    private CampaignRun Run(bool scheduled)
    {
        RunRecipientDraft[] units =
        [
            new("c-1", CampaignChannel.Push, null, null),
            new("ana@x.com", CampaignChannel.Email, "ana@x.com", null),
        ];
        return scheduled
            ? CampaignRun
                .StartScheduled(Tenant, _campaign.Id, Guid.NewGuid(), Guid.NewGuid(), TestFreeChannelGuard.Noon, units)
                .Value
            : CampaignRun.Start(Tenant, _campaign.Id, Guid.NewGuid(), "Manual", units).Value;
    }

    private Task<BuildingBlocks.Results.Result<TaxVision.Campaigns.Application.Runs.CampaignRunResponse>> ResumeAsync(
        CampaignRun run,
        FreeChannelsMode mode
    ) =>
        ApplyCampaignRunFundingHandler.Handle(
            new ApplyCampaignRunFundingCommand(Tenant, run.Id, RunFunding.Reserved, Slot: null, "corr"),
            _runs,
            new CampaignRunDispatcher(
                _campaigns,
                new FakeSenderProfileRepository(),
                new FakeFreeChannelLimitsReader(TestFreeChannelGuard.Limits(mode)),
                TestFreeChannelQuota.Create(_ledger, mode: mode)
            ),
            new FakeCampaignScheduleRepository(),
            new FakeUnitOfWork(),
            _bus,
            NullLogger<CampaignRun>.Instance,
            CancellationToken.None
        );
}
