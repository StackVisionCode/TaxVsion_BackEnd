using System.Reflection;
using BuildingBlocks.Messaging.CampaignsIntegrationEvents;
using BuildingBlocks.Persistence;
using BuildingBlocks.Results;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using TaxVision.Campaigns.Application.Runs;
using TaxVision.Campaigns.Application.Runs.Abstractions;
using TaxVision.Campaigns.Application.Runs.Commands;
using TaxVision.Campaigns.Application.Scheduling;
using TaxVision.Campaigns.Application.Scheduling.Commands;
using TaxVision.Campaigns.Domain.Campaigns;
using TaxVision.Campaigns.Domain.Runs;
using TaxVision.Campaigns.Domain.Scheduling;
using TaxVision.Campaigns.Domain.Unsubscribes;
using TaxVision.Campaigns.Tests.Fakes;
using Wolverine.Attributes;

namespace TaxVision.Campaigns.Tests.Application;

/// <summary>CMP-05 (BB-8): el run existe antes de llamar al Wallet y la reserva nunca cambia de referencia.</summary>
public sealed class StartCampaignRunHandlerTests
{
    private static readonly Guid Tenant = Guid.NewGuid();
    private static readonly Guid Actor = Guid.NewGuid();

    private readonly FakeCampaignRepository _campaigns = new();
    private readonly FakeCampaignRunRepository _runs = new();
    private readonly FakeCampaignScheduleRepository _schedules = new();
    private readonly FakeWalletSpendClient _wallet = new();
    private readonly FakeUnitOfWork _unitOfWork = new();
    private readonly FakeMessageBus _bus = new();
    private readonly FakeEmailUnsubscribeRepository _unsubscribes = new();
    private readonly CampaignSchedulerOptions _schedulerOptions = new();
    private readonly Campaign _campaign;

    public StartCampaignRunHandlerTests()
    {
        _campaign = Campaign
            .Create(Tenant, Actor, "Newsletter", CampaignChannel.Email, "body", "subj", CampaignPurpose.OfficeUpdate)
            .Value;
        _campaign.MarkReady();
        _campaigns.Campaigns.Add(_campaign);
        TestRunFlow.Route(_bus, _runs, _campaigns, _schedules, _unitOfWork);
    }

    private Task<Result<CampaignRunResponse>> StartAsync(Guid? campaignId = null) =>
        StartCampaignRunHandler.Handle(
            new StartCampaignRunCommand(
                Tenant,
                campaignId ?? _campaign.Id,
                Actor,
                [new StartRunRecipient("c1", "ana@x.com", null), new StartRunRecipient("c2", "beto@x.com", null)]
            ),
            _campaigns,
            _unsubscribes,
            new FakeMarketingConsentRepository(),
            new FakeOfficeFooterRefRepository().With(Tenant, "1 Main St, Austin, TX 78701"),
            Starter(),
            _bus,
            CancellationToken.None
        );

    private CampaignRunStarter Starter() =>
        new(
            _wallet,
            _campaigns,
            new FakeCorrelationContext(),
            new FakeTenantEntitlementModulesReader(),
            NullLogger<CampaignRunStarter>.Instance
        );

    private Task ResumeAsync(Guid runId) =>
        ResumeCreatedCampaignRunHandler.Handle(
            new ResumeCreatedCampaignRunCommand(Tenant, runId),
            _runs,
            _schedules,
            Options.Create(_schedulerOptions),
            Starter(),
            _bus,
            NullLogger<CampaignRun>.Instance,
            CancellationToken.None
        );

    [Theory]
    [InlineData(typeof(StartCampaignRunHandler), typeof(StartCampaignRunCommand))]
    [InlineData(typeof(StartCampaignRunFromAudienceHandler), typeof(StartCampaignRunFromAudienceCommand))]
    [InlineData(typeof(FireCampaignScheduleHandler), typeof(FireCampaignScheduleCommand))]
    [InlineData(typeof(ResumeCreatedCampaignRunHandler), typeof(ResumeCreatedCampaignRunCommand))]
    public void Wallet_call_runs_outside_a_transaction(Type handler, Type command)
    {
        var handle = handler
            .GetMethods(BindingFlags.Public | BindingFlags.Static)
            .Single(m => m.Name == "Handle" && m.GetParameters()[0].ParameterType == command);

        Assert.NotNull(handle.GetCustomAttribute<NonTransactionalAttribute>());
        Assert.DoesNotContain(handle.GetParameters(), parameter => parameter.ParameterType == typeof(IUnitOfWork));
    }

    // CA-01: send-now no envía borradores.
    [Fact]
    public async Task Send_now_rejects_a_draft()
    {
        var draft = Campaign
            .Create(Tenant, Actor, "Draft", CampaignChannel.Email, "body", "subj", CampaignPurpose.OfficeUpdate)
            .Value;
        _campaigns.Campaigns.Add(draft);

        var result = await StartAsync(draft.Id);

        Assert.Equal(CampaignErrors.NotReady, result.Error);
        Assert.Empty(_runs.Runs);
        Assert.Empty(_wallet.ReservedReferences);
    }

    // CA-01: send-now respeta las bajas del correo de campañas, igual que el envío por audiencia.
    [Fact]
    public async Task Send_now_skips_an_unsubscribed_email()
    {
        var row = EmailUnsubscribe.Issue(Tenant, "ana@x.com", null, DateTime.UtcNow).Value;
        row.Unsubscribe(DateTime.UtcNow, EmailUnsubscribeSource.Link);
        _unsubscribes.Rows.Add(row);

        var result = await StartAsync();

        Assert.True(result.IsSuccess);
        var ana = _runs.Runs.Single().Recipients.Single(r => r.Email == "ana@x.com");
        Assert.Equal(DispatchState.Skipped, ana.State);
        Assert.Equal("unsubscribed", ana.Reason);
    }

    [Fact]
    public async Task Run_is_committed_before_the_wallet_is_called()
    {
        var savedAtReserve = 0;
        var statusAtReserve = CampaignRunStatus.Failed;
        _wallet.OnReserve = () =>
        {
            savedAtReserve = _unitOfWork.SaveChangesCallCount;
            statusAtReserve = Assert.Single(_runs.Runs).Status;
        };

        var result = await StartAsync();

        Assert.True(result.IsSuccess);
        Assert.Equal(1, savedAtReserve);
        Assert.Equal(CampaignRunStatus.Created, statusAtReserve);
        Assert.Equal(CampaignRunStatus.Dispatching, Assert.Single(_runs.Runs).Status);
    }

    // Plantilla BB-8: el Wallet aceptó, el guardado falla y el barrido retoma sin otra reserva.
    [Fact]
    public async Task Start_FailsAfterWalletReserved_RetryReusesSameReference()
    {
        var route = _bus.OnInvoke!;
        _bus.OnInvoke = message =>
            message is ApplyCampaignRunFundingCommand
                ? throw new InvalidOperationException("Simulated save failure.")
                : route(message);

        var result = await StartAsync();

        Assert.True(result.IsSuccess);
        Assert.Equal(nameof(CampaignRunStatus.Created), result.Value.Status);
        Assert.Empty(_bus.OfType<CampaignDispatchRequestedIntegrationEvent>());

        _bus.OnInvoke = route;
        await ResumeAsync(result.Value.Id);

        var run = Assert.Single(_runs.Runs);
        Assert.Equal([run.Id, run.Id], _wallet.ReservedReferences);
        Assert.Equal(CampaignRunStatus.Dispatching, run.Status);
        Assert.Equal(2, _bus.OfType<CampaignDispatchRequestedIntegrationEvent>().Count());
    }

    [Fact]
    public async Task Manual_start_reserves_with_the_campaign_name_and_the_user()
    {
        await StartAsync();

        Assert.Equal("Newsletter", _wallet.LastDescription);
        Assert.Equal(Actor, _wallet.LastRequestedByUserId);
    }

    // El barrido no es una persona: la reserva va sin usuario, pero con el nombre de la campaña.
    [Fact]
    public async Task Resume_reserves_with_the_campaign_name_and_no_user()
    {
        var run = CreatedRun();

        await ResumeAsync(run.Id);

        Assert.Equal([run.Id], _wallet.ReservedReferences);
        Assert.Equal("Newsletter", _wallet.LastDescription);
        Assert.Null(_wallet.LastRequestedByUserId);
    }

    [Fact]
    public async Task WalletDown_RejectsTheRunAndReleasesWhateverWasReserved()
    {
        _wallet.ReserveResult = WalletReserveResult.Unreachable();

        var result = await StartAsync();

        Assert.Equal(CampaignRunErrors.WalletUnavailable, result.Error);
        var run = Assert.Single(_runs.Runs);
        Assert.Equal(CampaignRunStatus.Rejected, run.Status);
        Assert.Equal(run.Id, Assert.Single(_bus.OfType<ReleaseCampaignRunReservationCommand>()).RunId);
    }

    [Fact]
    public async Task InsufficientFunds_RejectsWithoutRelease()
    {
        _wallet.ReserveResult = new WalletReserveResult(true, false, 500, 100, 400, "USD");

        var result = await StartAsync();

        Assert.Equal("CampaignRun.InsufficientFunds", result.Error.Code);
        Assert.Equal(CampaignRunStatus.Rejected, Assert.Single(_runs.Runs).Status);
        Assert.Empty(_bus.Published);
    }

    [Fact]
    // PW-28: congelado por TaxOffix no es "falta saldo".
    public async Task FrozenWallet_RejectsWithItsOwnError()
    {
        _wallet.ReserveResult = new WalletReserveResult(true, false, 500, 900, 0, "USD", WalletFrozen: true);

        var result = await StartAsync();

        Assert.Equal(CampaignRunErrors.WalletFrozen, result.Error);
        Assert.Equal(CampaignRunStatus.Rejected, Assert.Single(_runs.Runs).Status);
        Assert.Empty(_bus.Published);
    }

    [Fact]
    public async Task Resume_WalletStillDown_KeepsWaitingWithinTheWindow()
    {
        var run = CreatedRun();
        _wallet.ReserveResult = WalletReserveResult.Unreachable();

        await ResumeAsync(run.Id);

        Assert.Equal(CampaignRunStatus.Created, run.Status);
        Assert.Empty(_bus.Published);
    }

    [Fact]
    public async Task Resume_WalletDownPastTheWindow_RejectsAndReleases()
    {
        var run = CreatedRun();
        _schedulerOptions.MaxFireDelay = TimeSpan.FromTicks(1);
        _wallet.ReserveResult = WalletReserveResult.Unreachable();

        await ResumeAsync(run.Id);

        Assert.Equal(CampaignRunStatus.Rejected, run.Status);
        Assert.Equal(run.Id, Assert.Single(_bus.OfType<ReleaseCampaignRunReservationCommand>()).RunId);
    }

    [Fact]
    public async Task Resume_CampaignArchived_RejectsAndReleases()
    {
        var run = CreatedRun();
        _campaign.Archive();

        await ResumeAsync(run.Id);

        Assert.Equal(CampaignRunStatus.Rejected, run.Status);
        Assert.Equal("campaign_archived", run.RejectionReason);
        Assert.Single(_bus.OfType<ReleaseCampaignRunReservationCommand>());
    }

    [Theory]
    [InlineData(ScheduleStatus.Active)]
    [InlineData(ScheduleStatus.Paused)]
    public async Task Resume_ScheduledRunOfALiveSchedule_IsLeftToItsNextClaim(ScheduleStatus status)
    {
        var (schedule, run) = ScheduledRun();
        if (status == ScheduleStatus.Paused)
            schedule.Pause();

        await ResumeAsync(run.Id);

        Assert.Equal(CampaignRunStatus.Created, run.Status);
        Assert.Empty(_wallet.ReservedReferences);
    }

    [Fact]
    public async Task Resume_ScheduledRunOfACancelledSchedule_RejectsAndReleases()
    {
        var (schedule, run) = ScheduledRun();
        schedule.Cancel();

        await ResumeAsync(run.Id);

        Assert.Equal(CampaignRunStatus.Rejected, run.Status);
        Assert.Empty(_wallet.ReservedReferences);
        Assert.Single(_bus.OfType<ReleaseCampaignRunReservationCommand>());
    }

    [Fact]
    public async Task Release_SettlesNothingConsumed()
    {
        var runId = Guid.NewGuid();

        await ReleaseCampaignRunReservationHandler.Handle(
            new ReleaseCampaignRunReservationCommand(Tenant, runId),
            _wallet,
            CancellationToken.None
        );

        Assert.Equal((runId, 0), Assert.Single(_wallet.Settlements));
    }

    private static RunRecipientDraft Unit() => new("c1", CampaignChannel.Email, "ana@x.com", null);

    private CampaignRun CreatedRun()
    {
        var run = CampaignRun.Start(Tenant, _campaign.Id, Actor, "Manual", [Unit()]).Value;
        _runs.Runs.Add(run);
        return run;
    }

    private (CampaignSchedule Schedule, CampaignRun Run) ScheduledRun()
    {
        var slot = DateTime.UtcNow.AddMinutes(-30);
        var schedule = CampaignSchedule.CreateOneTime(Tenant, _campaign.Id, slot, [], createdByUserId: Actor).Value;
        _schedules.Schedules.Add(schedule);
        var run = CampaignRun.StartScheduled(Tenant, _campaign.Id, Actor, schedule.Id, slot, [Unit()]).Value;
        _runs.Runs.Add(run);
        return (schedule, run);
    }

    [Theory]
    [InlineData(CampaignChannel.InApp, "InApp")]
    [InlineData(CampaignChannel.Push, "Push")]
    public async Task Send_now_is_rejected_while_a_chosen_channel_is_switched_off(
        CampaignChannel channel,
        string expected
    )
    {
        var campaign = Campaign
            .Create(
                Tenant,
                Actor,
                "Update",
                CampaignChannel.Email | channel,
                "body",
                "subj",
                CampaignPurpose.OfficeUpdate
            )
            .Value;
        campaign.MarkReady();
        _campaigns.Campaigns.Add(campaign);
        TestRunFlow.Route(
            _bus,
            _runs,
            _campaigns,
            _schedules,
            _unitOfWork,
            () => TestFreeChannelGuard.Create(_runs, pushEnabled: false, inAppEnabled: false)
        );

        var result = await StartAsync(campaign.Id);

        Assert.Equal("Campaign.Channel.Disabled", result.Error.Code);
        Assert.Equal(expected, result.Error.Params!["channel"]);
        Assert.Empty(_runs.Runs);
        Assert.Empty(_wallet.ReservedReferences);
    }
}
