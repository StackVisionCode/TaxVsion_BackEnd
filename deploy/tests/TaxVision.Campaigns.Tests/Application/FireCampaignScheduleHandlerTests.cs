using BuildingBlocks.Messaging.CampaignsIntegrationEvents;
using BuildingBlocks.Results;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using TaxVision.Campaigns.Application.Runs;
using TaxVision.Campaigns.Application.Runs.Abstractions;
using TaxVision.Campaigns.Application.Runs.Audience;
using TaxVision.Campaigns.Application.Runs.Commands;
using TaxVision.Campaigns.Application.Scheduling;
using TaxVision.Campaigns.Application.Scheduling.Commands;
using TaxVision.Campaigns.Domain.Campaigns;
using TaxVision.Campaigns.Domain.Contacts;
using TaxVision.Campaigns.Domain.Runs;
using TaxVision.Campaigns.Domain.Scheduling;
using TaxVision.Campaigns.Tests.Fakes;

namespace TaxVision.Campaigns.Tests.Application;

public sealed class FireCampaignScheduleHandlerTests
{
    private static readonly Guid Tenant = Guid.NewGuid();
    private static readonly Guid Creator = Guid.NewGuid();

    private sealed class Harness
    {
        public FakeCampaignScheduleRepository Schedules { get; } = new();
        public FakeCampaignRepository Campaigns { get; } = new();
        public FakeCampaignRunRepository Runs { get; } = new();
        public FakeContactRepository Contacts { get; } = new();
        public FakeContactListRepository Lists { get; } = new();
        public FakeCustomerAudienceClient Customers { get; } = new();
        public FakeWalletSpendClient Wallet { get; } = new();
        public FakeUnitOfWork UnitOfWork { get; } = new();
        public FakeMessageBus Bus { get; } = new();
        public CampaignSchedulerOptions Options { get; } = new();
        public FakeCampaignSmsWindowRepository SmsWindows { get; } = new();
        public FakeTenantEntitlementModulesReader Modules { get; } = new();
        public TaxVision.Campaigns.Application.Scheduling.Abstractions.IOfficeTimeZone Zone { get; set; } =
            UnknownOfficeZone.Instance;
        public bool PushEnabled { get; init; } = true;

        public TaxVision.Campaigns.Application.FreeChannels.FreeChannelGuard FreeChannels() =>
            TestFreeChannelGuard.Create(
                Runs,
                mode: Mode,
                zone: Zone,
                pushEnabled: PushEnabled,
                entitlements: Entitlements,
                quota: Quota()
            );

        public InMemoryQuotaLedger Ledger { get; } = new();
        public TaxVision.Campaigns.Domain.FreeChannels.FreeChannelEntitlements Entitlements { get; init; } =
            TaxVision.Campaigns.Domain.FreeChannels.FreeChannelEntitlements.Platform;

        public TaxVision.Campaigns.Application.FreeChannels.FreeChannelQuota Quota() =>
            TestFreeChannelQuota.Create(Ledger, Entitlements, Mode, zone: Zone);

        public TaxVision.Campaigns.Domain.FreeChannels.FreeChannelsMode Mode { get; init; }
        public Campaign Campaign { get; }
        public ContactList List { get; }

        public Harness()
        {
            TestRunFlow.Route(Bus, Runs, Campaigns, Schedules, UnitOfWork, FreeChannels, Quota);
            Campaign = TaxVision
                .Campaigns.Domain.Campaigns.Campaign.Create(
                    Tenant,
                    Creator,
                    "Newsletter",
                    CampaignChannel.Email,
                    "body",
                    "subj",
                    CampaignPurpose.OfficeUpdate
                )
                .Value;
            Campaign.MarkReady();
            Campaigns.Campaigns.Add(Campaign);
            List = ContactList.Create(Tenant, "L", null).Value;
            Lists.Seed(List);
        }

        public Contact AddContact(string email)
        {
            var contact = ConsentKit.Subscribed(
                Contact.Create(Tenant, null, email, null, ContactSource.Manual).Value,
                CampaignChannel.Email
            );
            Contacts.Seed(contact);
            List.AddMember(contact.Id);
            return contact;
        }

        public CampaignSchedule AddRecurring(DateTime slot, bool includeCustomers = false)
        {
            var schedule = CampaignSchedule
                .CreateRecurring(
                    Tenant,
                    Campaign.Id,
                    slot,
                    RecurrenceFrequency.Hourly,
                    null,
                    [List.Id],
                    includeCustomers,
                    createdByUserId: Creator
                )
                .Value;
            Schedules.Schedules.Add(schedule);
            return schedule;
        }

        public CampaignSchedule AddOneTime(DateTime slot)
        {
            var schedule = CampaignSchedule
                .CreateOneTime(Tenant, Campaign.Id, slot, [List.Id], createdByUserId: Creator)
                .Value;
            Schedules.Schedules.Add(schedule);
            return schedule;
        }

        public Task<Result<CampaignRunResponse>> FireAsync(CampaignSchedule schedule, Guid leaseToken, DateTime slot) =>
            FireCampaignScheduleHandler.Handle(
                new FireCampaignScheduleCommand(Tenant, schedule.Id, leaseToken, slot),
                Schedules,
                new ScheduledRunOpener(
                    Campaigns,
                    Runs,
                    new CampaignAudienceService(
                        Contacts,
                        Lists,
                        Customers,
                        new FakeCampaignCustomerAssignmentReader(),
                        Microsoft.Extensions.Options.Options.Create(new CampaignsVisibilityOptions())
                    ),
                    FreeChannels()
                ),
                Microsoft.Extensions.Options.Options.Create(Options),
                new CampaignRunStarter(
                    Wallet,
                    Campaigns,
                    new FakeCorrelationContext(),
                    Modules,
                    NullLogger<CampaignRunStarter>.Instance
                ),
                Bus,
                NullLogger<CampaignSchedule>.Instance,
                CancellationToken.None
            );
    }

    /// <summary>CMP-016: con dos runs de Push abiertos en la oficina, el slot espera unos minutos sin saltarse.</summary>
    [Fact]
    public async Task A_push_slot_waits_when_the_office_already_has_two_open_push_runs()
    {
        var h = new Harness
        {
            PushEnabled = true,
            Mode = TaxVision.Campaigns.Domain.FreeChannels.FreeChannelsMode.Enforce,
        };
        var push = Campaign
            .Create(Tenant, Creator, "Reminder", CampaignChannel.Push, "body", "subj", CampaignPurpose.OfficeUpdate)
            .Value;
        push.MarkReady();
        h.Campaigns.Campaigns.Add(push);
        h.Customers.Seed("ana@x.com", null);
        h.Runs.Runs.Add(FreeChannelRuns.Open(Tenant, "c-1", CampaignChannel.Push));
        h.Runs.Runs.Add(FreeChannelRuns.Open(Tenant, "c-2", CampaignChannel.Push));
        // Mediodía UTC: fuera de las horas silenciosas de una oficina sin zona.
        var slot = TestFreeChannelGuard.Noon;
        var schedule = CampaignSchedule
            .CreateOneTime(Tenant, push.Id, slot, [], includeCustomers: true, createdByUserId: Creator)
            .Value;
        h.Schedules.Schedules.Add(schedule);

        var result = await h.FireAsync(schedule, ScheduleLease.Take(schedule, DateTime.UtcNow.AddMinutes(2)), slot);

        Assert.Equal(CampaignErrors.ConcurrencyExceeded, result.Error);
        Assert.Equal(2, h.Runs.Runs.Count);
        Assert.Equal(ScheduleStatus.Active, schedule.Status);
        Assert.Equal(slot, schedule.NextFireAtUtc);
        Assert.True(schedule.DeferredUntilUtc > DateTime.UtcNow.AddMinutes(10));
    }

    /// <summary>CMP-015: un agendado Email + Push sin cuota Push manda el correo y deja el Push en Skipped(quota_exceeded).</summary>
    [Fact]
    public async Task An_email_and_push_slot_without_push_quota_sends_the_email_and_skips_the_push()
    {
        var h = new Harness
        {
            PushEnabled = true,
            Mode = TaxVision.Campaigns.Domain.FreeChannels.FreeChannelsMode.Enforce,
            Entitlements = TaxVision.Campaigns.Domain.FreeChannels.FreeChannelEntitlements.Platform with
            {
                PushRecipients = 0,
            },
        };
        var both = Campaign
            .Create(
                Tenant,
                Creator,
                "Reminder",
                CampaignChannel.Email | CampaignChannel.Push,
                "body",
                "subj",
                CampaignPurpose.OfficeUpdate
            )
            .Value;
        both.MarkReady();
        h.Campaigns.Campaigns.Add(both);
        h.Customers.Seed("ana@x.com", null);
        var slot = TestFreeChannelGuard.Noon;
        var schedule = CampaignSchedule
            .CreateOneTime(Tenant, both.Id, slot, [], includeCustomers: true, createdByUserId: Creator)
            .Value;
        h.Schedules.Schedules.Add(schedule);

        var result = await h.FireAsync(schedule, ScheduleLease.Take(schedule, DateTime.UtcNow.AddMinutes(2)), slot);

        Assert.True(result.IsSuccess, result.IsFailure ? result.Error.Code : null);
        var run = Assert.Single(h.Runs.Runs);
        var push = run.Recipients.Single(r => r.Channel == CampaignChannel.Push);
        Assert.Equal((DispatchState.Skipped, "quota_exceeded"), (push.State, push.Reason));
        Assert.NotEqual(DispatchState.Skipped, run.Recipients.Single(r => r.Channel == CampaignChannel.Email).State);
    }

    /// <summary>
    /// F1-04 (CA-03): la zona de la oficina ya no retiene el slot de SMS. El run se abre y cada SMS espera a la franja
    /// de su destinatario al despacharse.
    /// </summary>
    [Fact]
    public async Task An_sms_slot_at_night_in_the_office_zone_is_not_held_back_by_the_office_zone()
    {
        var h = new Harness { Zone = new NewYorkOffice() };
        // 23:00 del 18-nov en Nueva York = 04:00Z del 19 (las 20:00 en Los Ángeles).
        var slot = new DateTime(2026, 11, 19, 4, 0, 0, DateTimeKind.Utc);
        var schedule = SmsSchedule(h, slot);

        await h.FireAsync(schedule, ScheduleLease.Take(schedule, DateTime.UtcNow.AddMinutes(2)), slot);

        Assert.Null(schedule.DeferredUntilUtc);
    }

    private static CampaignSchedule SmsSchedule(Harness h, DateTime slot)
    {
        var sms = Campaign
            .Create(Tenant, Creator, "Reminder", CampaignChannel.Sms, "body", "subj", CampaignPurpose.OfficeUpdate)
            .Value;
        sms.MarkReady();
        h.Campaigns.Campaigns.Add(sms);
        var schedule = CampaignSchedule
            .CreateOneTime(Tenant, sms.Id, slot, [h.List.Id], createdByUserId: Creator)
            .Value;
        h.Schedules.Schedules.Add(schedule);
        return schedule;
    }

    private sealed class NewYorkOffice : TaxVision.Campaigns.Application.Scheduling.Abstractions.IOfficeTimeZone
    {
        public Task<BuildingBlocks.TimeZones.ResolvedTimeZone> ResolveAsync(Guid tenantId, CancellationToken ct) =>
            Task.FromResult(BuildingBlocks.TimeZones.ResolvedTimeZone.Resolve("America/New_York"));
    }

    // Oficina sin el módulo: el recurrente salta el slot atrasado y sigue con el próximo, sin run ni cobro.
    [Fact]
    public async Task A_recurring_slot_without_the_module_is_skipped_without_run_or_reservation()
    {
        var h = new Harness();
        h.Modules.Modules = ["clients"];
        h.AddContact("ana@x.com");
        var slot = DateTime.UtcNow.AddHours(-3);
        var schedule = h.AddRecurring(slot);

        var result = await h.FireAsync(schedule, ScheduleLease.Take(schedule, DateTime.UtcNow.AddMinutes(2)), slot);

        Assert.True(result.IsFailure);
        Assert.Empty(h.Runs.Runs);
        Assert.Empty(h.Wallet.ReservedReferences);
        Assert.Empty(h.Bus.OfType<CampaignDispatchRequestedIntegrationEvent>());
        Assert.Equal(ScheduleStatus.Active, schedule.Status);
        Assert.True(schedule.NextFireAtUtc > DateTime.UtcNow);
        Assert.Null(schedule.LeaseToken);
    }

    // CMP-024: una campaña que volvió a borrador no sale; el slot se salta y la recurrencia sigue.
    [Fact]
    public async Task A_recurring_slot_whose_campaign_went_back_to_draft_is_skipped()
    {
        var h = new Harness();
        h.AddContact("ana@x.com");
        h.Campaign.RevertToDraft();
        var slot = DateTime.UtcNow.AddMinutes(-1);
        var schedule = h.AddRecurring(slot);

        var result = await h.FireAsync(schedule, ScheduleLease.Take(schedule, DateTime.UtcNow.AddMinutes(2)), slot);

        Assert.Equal(CampaignErrors.NotReady, result.Error);
        Assert.Empty(h.Runs.Runs);
        Assert.Empty(h.Wallet.ReservedReferences);
        Assert.Empty(h.Bus.OfType<CampaignDispatchRequestedIntegrationEvent>());
        Assert.Equal(ScheduleStatus.Active, schedule.Status);
        Assert.True(schedule.NextFireAtUtc > DateTime.UtcNow);
        Assert.Null(schedule.LeaseToken);
    }

    // Oficina sin el módulo: el único vence en pausa y la oficina decide; al reactivarla no sale solo.
    [Fact]
    public async Task A_one_time_slot_without_the_module_is_paused_for_the_office_to_confirm()
    {
        var h = new Harness();
        h.Modules.Modules = [];
        h.AddContact("ana@x.com");
        var slot = DateTime.UtcNow.AddHours(-3);
        var schedule = h.AddOneTime(slot);

        var result = await h.FireAsync(schedule, ScheduleLease.Take(schedule, DateTime.UtcNow.AddMinutes(2)), slot);

        Assert.True(result.IsFailure);
        Assert.Empty(h.Runs.Runs);
        Assert.Empty(h.Wallet.ReservedReferences);
        Assert.Empty(h.Bus.OfType<CampaignDispatchRequestedIntegrationEvent>());
        Assert.Equal(ScheduleStatus.Paused, schedule.Status);
        Assert.Equal(SchedulePauseReason.MissedSlot, schedule.PauseReason);
        var notice = Assert.Single(h.Bus.OfType<CampaignScheduleMissedIntegrationEvent>());
        Assert.Equal((schedule.Id, "Newsletter", slot), (notice.ScheduleId, notice.CampaignName, notice.DueAtUtc));
        Assert.Null(schedule.LeaseToken);
        Assert.Equal(slot, schedule.NextFireAtUtc);
        Assert.Equal(0, schedule.OccurrenceCount);
    }

    // La oficina vuelve y alguien la reanuda: ahí sí sale, con el mismo horario.
    [Fact]
    public async Task A_missed_one_time_slot_fires_once_the_office_resumes_it()
    {
        var h = new Harness();
        h.Modules.Modules = [];
        h.AddContact("ana@x.com");
        var slot = DateTime.UtcNow.AddDays(-10);
        var schedule = h.AddOneTime(slot);
        await h.FireAsync(schedule, ScheduleLease.Take(schedule, DateTime.UtcNow.AddMinutes(2)), slot);

        h.Modules.Modules = ["campaigns"];
        Assert.False(schedule.IsClaimable(DateTime.UtcNow));
        Assert.True(schedule.Resume().IsSuccess);
        var result = await h.FireAsync(
            schedule,
            ScheduleLease.Take(schedule, DateTime.UtcNow.AddMinutes(2)),
            schedule.NextFireAtUtc!.Value
        );

        Assert.True(result.IsSuccess);
        Assert.Single(h.Runs.Runs);
    }

    // Con el módulo, o sin proyección todavía, dispara como siempre.
    [Fact]
    public async Task A_slot_with_the_module_fires()
    {
        var h = new Harness();
        h.Modules.Modules = ["Campaigns"];
        h.AddContact("ana@x.com");
        var slot = DateTime.UtcNow.AddMinutes(-1);
        var schedule = h.AddOneTime(slot);

        var result = await h.FireAsync(schedule, ScheduleLease.Take(schedule, DateTime.UtcNow.AddMinutes(2)), slot);

        Assert.True(result.IsSuccess);
        Assert.Single(h.Runs.Runs);
        Assert.Single(h.Wallet.ReservedReferences);
    }

    [Fact]
    public async Task Fire_CreatesRunAndMarksFiredInSameHandler()
    {
        var h = new Harness();
        h.AddContact("ana@x.com");
        h.AddContact("beto@x.com");
        var slot = DateTime.UtcNow.AddMinutes(-1);
        var schedule = h.AddRecurring(slot);
        var lease = ScheduleLease.Take(schedule, DateTime.UtcNow.AddMinutes(2));

        var result = await h.FireAsync(schedule, lease, slot);

        Assert.True(result.IsSuccess);
        var run = Assert.Single(h.Runs.Runs);
        Assert.Equal(schedule.Id, run.ScheduleId);
        Assert.Equal(run.Id, schedule.ActiveRunId);
        Assert.True(schedule.NextFireAtUtc > slot);
        Assert.Null(schedule.LeaseToken);
        Assert.Equal(2, h.Bus.OfType<CampaignDispatchRequestedIntegrationEvent>().Count());
        // La reserva usa el Id determinista del run: estable entre reintentos del mismo slot.
        Assert.Equal([run.Id], h.Wallet.ReservedReferences);
    }

    // Un agendado es automático: la reserva lleva el nombre de la campaña y ningún usuario.
    [Fact]
    public async Task Fire_reserves_with_the_campaign_name_and_no_user()
    {
        var h = new Harness();
        h.AddContact("ana@x.com");
        var slot = DateTime.UtcNow.AddMinutes(-1);
        var schedule = h.AddRecurring(slot);

        await h.FireAsync(schedule, ScheduleLease.Take(schedule, DateTime.UtcNow.AddMinutes(2)), slot);

        Assert.Single(h.Wallet.ReservedReferences);
        Assert.Equal("Newsletter", h.Wallet.LastDescription);
        Assert.Null(h.Wallet.LastRequestedByUserId);
    }

    [Fact]
    public async Task Fire_LeaseHeldByAnotherClaim_DoesNothing()
    {
        var h = new Harness();
        h.AddContact("ana@x.com");
        var slot = DateTime.UtcNow.AddMinutes(-1);
        var schedule = h.AddRecurring(slot);
        var leaseB = ScheduleLease.Take(schedule, DateTime.UtcNow.AddMinutes(2));

        var result = await h.FireAsync(schedule, Guid.NewGuid(), slot);

        Assert.True(result.IsFailure);
        Assert.Empty(h.Runs.Runs);
        Assert.Empty(h.Bus.Published);
        Assert.Equal(slot, schedule.NextFireAtUtc);
        Assert.Equal(leaseB, schedule.LeaseToken);
        Assert.Equal(0, schedule.OccurrenceCount);
    }

    [Fact]
    public async Task Fire_AllUnitsSkipped_ScheduleStaysClaimable()
    {
        var h = new Harness();
        h.AddContact("ana@x.com").OptOut(CampaignChannel.Email);
        h.AddContact("beto@x.com").OptOut(CampaignChannel.Email);
        var slot = DateTime.UtcNow.AddMinutes(-1);
        var schedule = h.AddRecurring(slot);
        var lease = ScheduleLease.Take(schedule, DateTime.UtcNow.AddMinutes(2));

        await h.FireAsync(schedule, lease, slot);

        // El resolver excluye a los dados de baja: no hay unidades, no se crea run y el agendado avanza libre.
        Assert.Empty(h.Bus.OfType<CampaignDispatchRequestedIntegrationEvent>());
        Assert.Null(schedule.ActiveRunId);
        Assert.True(schedule.IsClaimable(schedule.NextFireAtUtc!.Value));
    }

    [Fact]
    public async Task Fire_AudienceIncomplete_DoesNotAdvanceSchedule()
    {
        var h = new Harness();
        h.Customers.IsComplete = false;
        h.Customers.Seed("a@x.com", null);
        var slot = DateTime.UtcNow.AddMinutes(-10);
        var schedule = h.AddRecurring(slot, includeCustomers: true);
        var lease = ScheduleLease.Take(schedule, DateTime.UtcNow.AddMinutes(2));

        await Assert.ThrowsAsync<CustomerAudienceUnavailableException>(() => h.FireAsync(schedule, lease, slot));

        // Transitorio: rollback, el lease vence y el próximo claim reintenta el mismo slot.
        Assert.Equal(slot, schedule.NextFireAtUtc);
        Assert.Equal(0, schedule.OccurrenceCount);
        Assert.Empty(h.Runs.Runs);
        Assert.Empty(h.Bus.Published);
    }

    [Fact]
    public async Task Fire_AudienceIncompleteBeyondMaxDelay_SkipsSlot()
    {
        var h = new Harness();
        h.Customers.IsComplete = false;
        var slot = DateTime.UtcNow.AddHours(-7);
        var schedule = h.AddRecurring(slot, includeCustomers: true);
        var lease = ScheduleLease.Take(schedule, DateTime.UtcNow.AddMinutes(2));

        var result = await h.FireAsync(schedule, lease, slot);

        Assert.True(result.IsFailure);
        Assert.Equal(CampaignRunErrors.AudienceIncomplete, result.Error);
        Assert.True(schedule.NextFireAtUtc > DateTime.UtcNow);
        Assert.Null(schedule.ActiveRunId);
        Assert.Empty(h.Runs.Runs);
    }

    [Fact]
    public async Task Fire_WalletUnavailable_DoesNotAdvanceSlot()
    {
        var h = new Harness();
        h.AddContact("ana@x.com");
        h.Wallet.ReserveResult = WalletReserveResult.Unreachable();
        var slot = DateTime.UtcNow.AddMinutes(-1);
        var schedule = h.AddRecurring(slot);
        var lease = ScheduleLease.Take(schedule, DateTime.UtcNow.AddMinutes(2));

        var result = await h.FireAsync(schedule, lease, slot);

        Assert.Equal(CampaignRunErrors.WalletUnavailable, result.Error);
        Assert.Equal(slot, schedule.NextFireAtUtc);
        Assert.Equal(0, schedule.OccurrenceCount);
        Assert.Null(schedule.LastFiredAtUtc);
        // El run espera en Created: el próximo claim lo retoma con la misma referencia.
        Assert.Equal(CampaignRunStatus.Created, Assert.Single(h.Runs.Runs).Status);
        Assert.Empty(h.Bus.Published);
    }

    [Fact]
    public async Task Fire_OneTimeWalletUnavailable_StaysActive()
    {
        var h = new Harness();
        h.AddContact("ana@x.com");
        h.Wallet.ReserveResult = WalletReserveResult.Unreachable();
        var slot = DateTime.UtcNow.AddMinutes(-1);
        var schedule = h.AddOneTime(slot);
        var lease = ScheduleLease.Take(schedule, DateTime.UtcNow.AddMinutes(2));

        await h.FireAsync(schedule, lease, slot);

        Assert.Equal(ScheduleStatus.Active, schedule.Status);
        Assert.Equal(slot, schedule.NextFireAtUtc);
    }

    [Fact]
    public async Task Fire_WalletBackOnNextClaim_FiresSameSlotWithSameReference()
    {
        var h = new Harness();
        h.AddContact("ana@x.com");
        h.AddContact("beto@x.com");
        h.Wallet.ReserveResult = WalletReserveResult.Unreachable();
        var slot = DateTime.UtcNow.AddMinutes(-1);
        var schedule = h.AddOneTime(slot);
        await h.FireAsync(schedule, ScheduleLease.Take(schedule, DateTime.UtcNow.AddMinutes(2)), slot);

        h.Wallet.ReserveResult = new WalletReserveResult(true, true, 0, 0, 0, "USD");
        var result = await h.FireAsync(schedule, ScheduleLease.Take(schedule, DateTime.UtcNow.AddMinutes(2)), slot);

        Assert.True(result.IsSuccess);
        var run = Assert.Single(h.Runs.Runs);
        Assert.Equal(ScheduledRunId.For(schedule.Id, slot), run.Id);
        Assert.Equal([run.Id, run.Id], h.Wallet.ReservedReferences);
        Assert.Equal(2, h.Bus.OfType<CampaignDispatchRequestedIntegrationEvent>().Count());
        Assert.Equal(ScheduleStatus.Completed, schedule.Status);
        Assert.Equal(1, schedule.OccurrenceCount);
    }

    [Fact]
    // PW-06 (D-39): sin saldo no se pierde el envío: queda en pausa y la oficina se entera.
    public async Task Fire_InsufficientFunds_PausesAndTellsTheOffice()
    {
        var h = new Harness();
        h.AddContact("ana@x.com");
        h.Wallet.ReserveResult = new WalletReserveResult(true, false, 500, 100, 400, "USD");
        var slot = DateTime.UtcNow.AddMinutes(-1);
        var schedule = h.AddOneTime(slot);
        var lease = ScheduleLease.Take(schedule, DateTime.UtcNow.AddMinutes(2));

        var result = await h.FireAsync(schedule, lease, slot);

        Assert.True(result.IsFailure);
        Assert.Equal(CampaignRunStatus.Rejected, Assert.Single(h.Runs.Runs).Status);
        Assert.Equal(ScheduleStatus.Paused, schedule.Status);
        Assert.Equal("InsufficientFunds", CampaignScheduleResponse.From(schedule).PauseReason);
        Assert.Equal(0, schedule.OccurrenceCount);
        var notice = Assert.Single(h.Bus.OfType<CampaignSchedulePausedNoFundsIntegrationEvent>());
        Assert.Equal((Tenant, schedule.Id, 400L), (notice.TenantId, notice.ScheduleId, notice.DeficitMicros));
        Assert.Equal("Newsletter", notice.CampaignName);
    }

    [Fact]
    // PW-28: congelado por TaxOffix, recargar no lo arregla: espera a que la oficina la reanude.
    public async Task Fire_FrozenWallet_PausesWithoutAskingForMoney()
    {
        var h = new Harness();
        h.AddContact("ana@x.com");
        h.Wallet.ReserveResult = new WalletReserveResult(true, false, 500, 900, 0, "USD", WalletFrozen: true);
        var slot = DateTime.UtcNow.AddMinutes(-1);
        var schedule = h.AddOneTime(slot);
        var lease = ScheduleLease.Take(schedule, DateTime.UtcNow.AddMinutes(2));

        var result = await h.FireAsync(schedule, lease, slot);

        Assert.Equal(CampaignRunErrors.WalletFrozen, result.Error);
        Assert.Equal(SchedulePauseReason.WalletUnavailable, schedule.PauseReason);
        Assert.True(schedule.ResumeAfterTopUp(DateTime.UtcNow).IsFailure);
        Assert.Empty(h.Bus.OfType<CampaignSchedulePausedNoFundsIntegrationEvent>());

        Assert.True(schedule.Resume(DateTime.UtcNow).IsSuccess);
        Assert.Equal(0, schedule.OccurrenceCount);
        Assert.NotNull(schedule.NextFireAtUtc);
    }

    [Fact]
    public async Task Fire_AfterTheTopUp_SendsToTheAudienceOfThatMoment()
    {
        var h = new Harness();
        h.AddContact("ana@x.com");
        var optedOut = h.AddContact("beto@x.com");
        h.Wallet.ReserveResult = new WalletReserveResult(true, false, 500, 100, 400, "USD");
        var slot = DateTime.UtcNow.AddMinutes(-1);
        var schedule = h.AddOneTime(slot);
        await h.FireAsync(schedule, ScheduleLease.Take(schedule, DateTime.UtcNow.AddMinutes(2)), slot);

        // Mientras estaba en pausa, uno se dio de baja.
        optedOut.OptOut(CampaignChannel.Email);
        h.Wallet.ReserveResult = new WalletReserveResult(true, true, 0, 0, 0, "USD");
        Assert.True(schedule.ResumeAfterTopUp(DateTime.UtcNow).IsSuccess);
        var retry = schedule.NextFireAtUtc!.Value;
        var result = await h.FireAsync(schedule, ScheduleLease.Take(schedule, DateTime.UtcNow.AddMinutes(2)), retry);

        Assert.True(result.IsSuccess);
        Assert.Equal("ana@x.com", Assert.Single(h.Bus.OfType<CampaignDispatchRequestedIntegrationEvent>()).Email);
        Assert.Equal(ScheduleStatus.Completed, schedule.Status);
    }

    [Fact]
    public async Task Fire_WalletUnavailableBeyondMaxDelay_SkipsSlotWithRejectedRun()
    {
        var h = new Harness();
        h.AddContact("ana@x.com");
        h.Wallet.ReserveResult = WalletReserveResult.Unreachable();
        var slot = DateTime.UtcNow.AddHours(-7);
        var schedule = h.AddRecurring(slot);
        var lease = ScheduleLease.Take(schedule, DateTime.UtcNow.AddMinutes(2));

        var result = await h.FireAsync(schedule, lease, slot);

        Assert.Equal(CampaignRunErrors.WalletUnavailable, result.Error);
        var run = Assert.Single(h.Runs.Runs);
        Assert.Equal(CampaignRunStatus.Rejected, run.Status);
        Assert.Equal("wallet_unavailable", run.RejectionReason);
        Assert.True(schedule.NextFireAtUtc > DateTime.UtcNow);
        Assert.Null(schedule.ActiveRunId);
        Assert.Equal(run.Id, Assert.Single(h.Bus.OfType<ReleaseCampaignRunReservationCommand>()).RunId);
    }

    // Decisión del dueño (2026-11-06): un OneTime no se completa sin enviar; la oficina decide.
    [Fact]
    public async Task Fire_OneTimeWalletUnavailableBeyondMaxDelay_PausesForTheOffice()
    {
        var h = new Harness();
        h.AddContact("ana@x.com");
        h.Wallet.ReserveResult = WalletReserveResult.Unreachable();
        var slot = DateTime.UtcNow.AddHours(-7);
        var schedule = h.AddOneTime(slot);
        var lease = ScheduleLease.Take(schedule, DateTime.UtcNow.AddMinutes(2));

        var result = await h.FireAsync(schedule, lease, slot);

        Assert.Equal(CampaignRunErrors.WalletUnavailable, result.Error);
        Assert.Equal(ScheduleStatus.Paused, schedule.Status);
        Assert.Equal(slot, schedule.NextFireAtUtc);
        Assert.Equal(0, schedule.OccurrenceCount);
        Assert.Empty(h.Bus.Published);
        Assert.Equal(CampaignRunStatus.Created, Assert.Single(h.Runs.Runs).Status);
    }

    // CMP-19: la oficina ve por qué quedó pausado, no solo que lo está.
    [Fact]
    public async Task Fire_OneTimeWalletUnavailable_SaysWhyItPaused()
    {
        var h = new Harness();
        h.AddContact("ana@x.com");
        h.Wallet.ReserveResult = WalletReserveResult.Unreachable();
        var slot = DateTime.UtcNow.AddHours(-7);
        var schedule = h.AddOneTime(slot);

        await h.FireAsync(schedule, ScheduleLease.Take(schedule, DateTime.UtcNow.AddMinutes(2)), slot);

        Assert.Equal("WalletUnavailable", CampaignScheduleResponse.From(schedule).PauseReason);
    }

    [Fact]
    public async Task Fire_OneTimePausedThenResumed_SendsTheSameSlotOnce()
    {
        var h = new Harness();
        h.AddContact("ana@x.com");
        h.Wallet.ReserveResult = WalletReserveResult.Unreachable();
        var slot = DateTime.UtcNow.AddHours(-7);
        var schedule = h.AddOneTime(slot);
        await h.FireAsync(schedule, ScheduleLease.Take(schedule, DateTime.UtcNow.AddMinutes(2)), slot);

        schedule.Resume();
        h.Wallet.ReserveResult = new WalletReserveResult(true, true, 0, 0, 0, "USD");
        var result = await h.FireAsync(schedule, ScheduleLease.Take(schedule, DateTime.UtcNow.AddMinutes(2)), slot);

        Assert.True(result.IsSuccess);
        var run = Assert.Single(h.Runs.Runs);
        Assert.Equal(CampaignRunStatus.Dispatching, run.Status);
        Assert.Equal([run.Id, run.Id], h.Wallet.ReservedReferences);
        Assert.Single(h.Bus.OfType<CampaignDispatchRequestedIntegrationEvent>());
        Assert.Equal(ScheduleStatus.Completed, schedule.Status);
    }

    // Sin saldo no cambia: el OneTime cierra con el run rechazado, aunque el slot sea viejo.
    [Fact]
    public async Task Fire_OneTimeInsufficientFundsBeyondMaxDelay_AlsoPauses()
    {
        var h = new Harness();
        h.AddContact("ana@x.com");
        h.Wallet.ReserveResult = new WalletReserveResult(true, false, 500, 100, 400, "USD");
        var slot = DateTime.UtcNow.AddHours(-7);
        var schedule = h.AddOneTime(slot);

        await h.FireAsync(schedule, ScheduleLease.Take(schedule, DateTime.UtcNow.AddMinutes(2)), slot);

        // PW-06: sin saldo siempre espera la recarga; el tope de demora es solo para fallos del Wallet.
        Assert.Equal(ScheduleStatus.Paused, schedule.Status);
        Assert.Equal(SchedulePauseReason.InsufficientFunds, schedule.PauseReason);
        Assert.Equal(CampaignRunStatus.Rejected, Assert.Single(h.Runs.Runs).Status);
    }

    // Lo que ya salió no se repite: un slot con su run cerrado solo avanza.
    [Fact]
    public async Task Fire_SlotWithAClosedRun_AdvancesWithoutSending()
    {
        var h = new Harness();
        var contact = h.AddContact("ana@x.com");
        var slot = DateTime.UtcNow.AddMinutes(-1);
        var schedule = h.AddRecurring(slot);
        var run = CampaignRun
            .StartScheduled(
                Tenant,
                h.Campaign.Id,
                Creator,
                schedule.Id,
                slot,
                [new RunRecipientDraft(contact.Id.ToString("N"), CampaignChannel.Email, "ana@x.com", null)]
            )
            .Value;
        run.Reject("wallet_unavailable");
        h.Runs.Runs.Add(run);

        var result = await h.FireAsync(schedule, ScheduleLease.Take(schedule, DateTime.UtcNow.AddMinutes(2)), slot);

        Assert.Equal(CampaignRunErrors.NotCreated, result.Error);
        Assert.True(schedule.NextFireAtUtc > slot);
        Assert.Empty(h.Wallet.ReservedReferences);
        Assert.Empty(h.Bus.Published);
    }

    [Fact]
    public async Task Fire_SaveFails_PublishesNoDispatch()
    {
        var h = new Harness();
        h.AddContact("ana@x.com");
        var slot = DateTime.UtcNow.AddMinutes(-1);
        var schedule = h.AddRecurring(slot);
        var lease = ScheduleLease.Take(schedule, DateTime.UtcNow.AddMinutes(2));
        h.UnitOfWork.FailNextSave = true;

        await Assert.ThrowsAsync<InvalidOperationException>(() => h.FireAsync(schedule, lease, slot));

        Assert.Empty(h.Bus.Published);
    }
}
