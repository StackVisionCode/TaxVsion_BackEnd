using TaxVision.Campaigns.Domain.Campaigns;
using TaxVision.Campaigns.Domain.Scheduling;
using TaxVision.Campaigns.Tests.Fakes;

namespace TaxVision.Campaigns.Tests.Domain;

public sealed class CampaignScheduleTests
{
    private static readonly Guid Tenant = Guid.NewGuid();
    private static readonly Guid Campaign = Guid.NewGuid();

    [Fact]
    public void CreateRecurring_requires_positive_interval()
    {
        var result = CampaignSchedule.CreateRecurring(
            Tenant,
            Campaign,
            DateTime.UtcNow,
            RecurrenceFrequency.Custom,
            0,
            []
        );
        Assert.True(result.IsFailure);
        Assert.Equal(CampaignScheduleErrors.IntervalInvalid, result.Error);
    }

    // CMP-016: con Push o In-App la agenda no puede repetir antes de 24 h.
    [Theory]
    [InlineData(CampaignChannel.Push)]
    [InlineData(CampaignChannel.InApp)]
    [InlineData(CampaignChannel.Email | CampaignChannel.Push)]
    public void A_custom_interval_of_fifteen_minutes_with_a_free_channel_is_too_short(CampaignChannel channels)
    {
        var result = CampaignSchedule.CreateRecurring(
            Tenant,
            Campaign,
            DateTime.UtcNow,
            RecurrenceFrequency.Custom,
            15,
            [],
            freeChannels: channels
        );

        Assert.True(result.IsFailure);
        Assert.Equal(CampaignScheduleErrors.IntervalTooShort, result.Error);
        Assert.Equal("Campaign.Schedule.IntervalTooShort", result.Error.Code);
    }

    [Fact]
    public void Hourly_with_push_is_too_short_and_daily_is_allowed()
    {
        var hourly = CampaignSchedule.CreateRecurring(
            Tenant,
            Campaign,
            DateTime.UtcNow,
            RecurrenceFrequency.Hourly,
            null,
            [],
            freeChannels: CampaignChannel.Push
        );
        var daily = CampaignSchedule.CreateRecurring(
            Tenant,
            Campaign,
            DateTime.UtcNow,
            RecurrenceFrequency.Daily,
            null,
            [],
            freeChannels: CampaignChannel.Push
        );
        var customDay = CampaignSchedule.CreateRecurring(
            Tenant,
            Campaign,
            DateTime.UtcNow,
            RecurrenceFrequency.Custom,
            24 * 60,
            [],
            freeChannels: CampaignChannel.Push
        );

        Assert.Equal(CampaignScheduleErrors.IntervalTooShort, hourly.Error);
        Assert.True(daily.IsSuccess);
        Assert.True(customDay.IsSuccess);
    }

    [Fact]
    public void Email_only_keeps_the_short_interval()
    {
        var result = CampaignSchedule.CreateRecurring(
            Tenant,
            Campaign,
            DateTime.UtcNow,
            RecurrenceFrequency.Custom,
            15,
            [],
            freeChannels: CampaignChannel.Email
        );

        Assert.True(result.IsSuccess);
    }

    // CMP-19
    [Fact]
    public void Pausing_by_hand_records_it_and_resuming_clears_it()
    {
        var schedule = CampaignSchedule.CreateOneTime(Tenant, Campaign, DateTime.UtcNow, []).Value;

        schedule.Pause();
        Assert.Equal(SchedulePauseReason.ByUser, schedule.PauseReason);

        schedule.Resume();
        Assert.Null(schedule.PauseReason);
    }

    [Fact]
    public void Offboarding_records_why_and_does_not_overwrite_an_earlier_reason()
    {
        var active = CampaignSchedule.CreateOneTime(Tenant, Campaign, DateTime.UtcNow, []).Value;
        var alreadyPaused = CampaignSchedule.CreateOneTime(Tenant, Campaign, DateTime.UtcNow, []).Value;
        alreadyPaused.Pause(SchedulePauseReason.WalletUnavailable);

        active.PauseOnOffboarding();
        alreadyPaused.PauseOnOffboarding();

        Assert.Equal(SchedulePauseReason.OwnerOffboarded, active.PauseReason);
        Assert.Equal(SchedulePauseReason.WalletUnavailable, alreadyPaused.PauseReason);
    }

    [Fact]
    public void Taking_over_clears_the_reason()
    {
        var schedule = CampaignSchedule.CreateOneTime(Tenant, Campaign, DateTime.UtcNow, []).Value;
        schedule.PauseOnOffboarding();

        schedule.ResumeTakingOver(Guid.NewGuid(), actorCanViewAllCustomers: true);

        Assert.Null(schedule.PauseReason);
    }

    [Fact]
    public void OneTime_MarkFired_completes_and_clears_next()
    {
        var schedule = CampaignSchedule.CreateOneTime(Tenant, Campaign, DateTime.UtcNow, []).Value;
        var runId = Guid.NewGuid();

        schedule.MarkFired(runId, DateTime.UtcNow);

        Assert.Equal(ScheduleStatus.Completed, schedule.Status);
        Assert.Null(schedule.NextFireAtUtc);
        Assert.Equal(runId, schedule.ActiveRunId);
    }

    [Fact]
    public void Recurring_MarkFired_coalesces_missed_slots_to_next_future()
    {
        // NextFire muy atrasado (servicio caído): al disparar, avanza al próximo slot FUTURO, no uno por cada perdido.
        var start = DateTime.UtcNow.AddMinutes(-100);
        var schedule = CampaignSchedule
            .CreateRecurring(Tenant, Campaign, start, RecurrenceFrequency.Custom, 10, [])
            .Value;

        var now = DateTime.UtcNow;
        schedule.MarkFired(Guid.NewGuid(), now);

        Assert.Equal(ScheduleStatus.Active, schedule.Status);
        Assert.NotNull(schedule.NextFireAtUtc);
        Assert.True(schedule.NextFireAtUtc > now, "next fire must be in the future (coalesced)");
    }

    [Fact]
    public void MarkFired_with_empty_runId_does_not_set_overlap_guard()
    {
        var schedule = CampaignSchedule
            .CreateRecurring(Tenant, Campaign, DateTime.UtcNow, RecurrenceFrequency.Custom, 10, [])
            .Value;
        schedule.MarkFired(Guid.Empty, DateTime.UtcNow);
        Assert.Null(schedule.ActiveRunId);
    }

    [Fact]
    public void ReleaseActiveRun_clears_only_matching_run()
    {
        var schedule = CampaignSchedule.CreateOneTime(Tenant, Campaign, DateTime.UtcNow, []).Value;
        var runId = Guid.NewGuid();
        schedule.MarkFired(runId, DateTime.UtcNow);

        schedule.ReleaseActiveRun(Guid.NewGuid()); // otro run: no-op
        Assert.Equal(runId, schedule.ActiveRunId);

        schedule.ReleaseActiveRun(runId);
        Assert.Null(schedule.ActiveRunId);
    }

    [Fact]
    public void IsClaimable_true_only_when_active_due_unleased_and_no_active_run()
    {
        var past = DateTime.UtcNow.AddMinutes(-1);
        var schedule = CampaignSchedule.CreateOneTime(Tenant, Campaign, past, []).Value;
        Assert.True(schedule.IsClaimable(DateTime.UtcNow));

        schedule.Pause();
        Assert.False(schedule.IsClaimable(DateTime.UtcNow));
    }

    [Fact]
    public void Pause_resume_cancel_transitions()
    {
        var schedule = CampaignSchedule
            .CreateRecurring(Tenant, Campaign, DateTime.UtcNow, RecurrenceFrequency.Custom, 10, [])
            .Value;

        Assert.True(schedule.Pause().IsSuccess);
        Assert.True(schedule.Pause().IsFailure); // ya no está Active
        Assert.True(schedule.Resume().IsSuccess);
        Assert.True(schedule.Cancel().IsSuccess);
        Assert.Equal(ScheduleStatus.Cancelled, schedule.Status);
        Assert.Null(schedule.NextFireAtUtc);
    }

    // ---------------------------------------------------------------------
    // Recurrencia: frecuencias nombradas + fin por fecha/cantidad
    // ---------------------------------------------------------------------

    [Theory]
    [InlineData(RecurrenceFrequency.Hourly, 60)] // +1h
    [InlineData(RecurrenceFrequency.Daily, 24 * 60)]
    [InlineData(RecurrenceFrequency.Weekly, 7 * 24 * 60)]
    public void Named_frequency_advances_by_calendar_step(RecurrenceFrequency freq, int expectedMinutes)
    {
        var start = DateTime.UtcNow.AddMinutes(1); // futuro cercano: un solo avance
        var schedule = CampaignSchedule.CreateRecurring(Tenant, Campaign, start, freq, null, []).Value;

        schedule.MarkFired(Guid.NewGuid(), start);

        Assert.Equal(ScheduleStatus.Active, schedule.Status);
        Assert.Equal(start.AddMinutes(expectedMinutes), schedule.NextFireAtUtc);
    }

    [Fact]
    public void Monthly_frequency_uses_calendar_month()
    {
        var start = new DateTime(2026, 1, 31, 9, 0, 0, DateTimeKind.Utc);
        var schedule = CampaignSchedule
            .CreateRecurring(Tenant, Campaign, start, RecurrenceFrequency.Monthly, null, [])
            .Value;

        schedule.MarkFired(Guid.NewGuid(), start);

        // AddMonths hace clamp de fin de mes: 31-ene → 28-feb.
        Assert.Equal(new DateTime(2026, 2, 28, 9, 0, 0, DateTimeKind.Utc), schedule.NextFireAtUtc);
    }

    [Fact]
    public void Custom_frequency_requires_interval()
    {
        var result = CampaignSchedule.CreateRecurring(
            Tenant,
            Campaign,
            DateTime.UtcNow,
            RecurrenceFrequency.Custom,
            null,
            []
        );
        Assert.True(result.IsFailure);
        Assert.Equal(CampaignScheduleErrors.IntervalInvalid, result.Error);
    }

    [Fact]
    public void End_date_before_start_is_rejected()
    {
        var start = DateTime.UtcNow.AddDays(1);
        var result = CampaignSchedule.CreateRecurring(
            Tenant,
            Campaign,
            start,
            RecurrenceFrequency.Daily,
            null,
            [],
            endsAtUtc: start.AddHours(-1)
        );
        Assert.True(result.IsFailure);
        Assert.Equal(CampaignScheduleErrors.EndBeforeStart, result.Error);
    }

    [Fact]
    public void Non_positive_max_occurrences_is_rejected()
    {
        var result = CampaignSchedule.CreateRecurring(
            Tenant,
            Campaign,
            DateTime.UtcNow,
            RecurrenceFrequency.Daily,
            null,
            [],
            maxOccurrences: 0
        );
        Assert.True(result.IsFailure);
        Assert.Equal(CampaignScheduleErrors.MaxOccurrencesInvalid, result.Error);
    }

    [Fact]
    public void Max_occurrences_completes_after_last_fire()
    {
        var start = DateTime.UtcNow.AddMinutes(1);
        var schedule = CampaignSchedule
            .CreateRecurring(Tenant, Campaign, start, RecurrenceFrequency.Hourly, null, [], maxOccurrences: 2)
            .Value;

        schedule.MarkFired(Guid.NewGuid(), start); // 1er disparo
        Assert.Equal(ScheduleStatus.Active, schedule.Status);
        Assert.Equal(1, schedule.OccurrenceCount);
        Assert.NotNull(schedule.NextFireAtUtc);

        schedule.MarkFired(Guid.NewGuid(), schedule.NextFireAtUtc!.Value); // 2do: tope alcanzado
        Assert.Equal(ScheduleStatus.Completed, schedule.Status);
        Assert.Equal(2, schedule.OccurrenceCount);
        Assert.Null(schedule.NextFireAtUtc);
    }

    [Fact]
    public void End_date_completes_when_next_slot_passes_it()
    {
        var start = DateTime.UtcNow.AddMinutes(1);
        // Fin justo antes del 2do slot (start + ~1 día): tras el 1er disparo no quedan más.
        var schedule = CampaignSchedule
            .CreateRecurring(
                Tenant,
                Campaign,
                start,
                RecurrenceFrequency.Daily,
                null,
                [],
                endsAtUtc: start.AddHours(12)
            )
            .Value;

        schedule.MarkFired(Guid.NewGuid(), start);

        Assert.Equal(ScheduleStatus.Completed, schedule.Status);
        Assert.Null(schedule.NextFireAtUtc);
    }

    [Fact]
    public void ContactListIds_roundtrips_from_csv()
    {
        var a = Guid.NewGuid();
        var b = Guid.NewGuid();
        var schedule = CampaignSchedule.CreateOneTime(Tenant, Campaign, DateTime.UtcNow, [a, b, a]).Value;
        var ids = schedule.ContactListIds();
        Assert.Equal(2, ids.Count); // deduped
        Assert.Contains(a, ids);
        Assert.Contains(b, ids);
    }

    // ---------------------------------------------------------------------
    // A1 — el schedule congela la visibilidad de quien lo agendó
    // ---------------------------------------------------------------------

    /// <summary>
    /// El scheduler dispara con un actor de sistema, así que corría con la visibilidad abierta: un
    /// preparador que solo ve sus clientes asignados agendaba una campaña y el envío salía a la cartera
    /// completa de la oficina. La decisión de audiencia se toma al agendar; el disparo solo la ejecuta.
    /// </summary>
    [Fact]
    public void A_schedule_remembers_who_created_it_and_what_that_person_could_see()
    {
        var creator = Guid.NewGuid();

        var schedule = CampaignSchedule
            .CreateRecurring(
                Tenant,
                Campaign,
                DateTime.UtcNow,
                RecurrenceFrequency.Custom,
                60,
                [],
                includeCustomers: true,
                createdByUserId: creator,
                creatorCanViewAllCustomers: false
            )
            .Value;

        Assert.Equal(creator, schedule.CreatedByUserId);
        Assert.False(schedule.CreatorCanViewAllCustomers);
    }

    /// <summary>
    /// §R.7 — un schedule creado antes de esta fase no sabe qué veía su creador. Asumir que veía POCO
    /// cambiaría a quién se le envía un correo ya agendado, en silencio: el default abierto conserva el
    /// comportamiento actual (y la migración usa el mismo default para las filas existentes).
    /// </summary>
    [Fact]
    public void A_schedule_without_a_recorded_creator_keeps_the_open_visibility()
    {
        var schedule = CampaignSchedule.CreateOneTime(Tenant, Campaign, DateTime.UtcNow, []).Value;

        Assert.Null(schedule.CreatedByUserId);
        Assert.True(schedule.CreatorCanViewAllCustomers);
    }

    [Fact]
    public void Handing_over_on_offboarding_fires_as_the_successor_with_their_visibility_and_keeps_the_creator()
    {
        var creator = Guid.NewGuid();
        var successor = Guid.NewGuid();
        var schedule = CampaignSchedule
            .CreateOneTime(Tenant, Campaign, DateTime.UtcNow.AddDays(1), [], createdByUserId: creator)
            .Value;
        schedule.Pause();

        var result = schedule.HandOverOnOffboarding(successor, successorCanViewAllCustomers: false);

        Assert.True(result.IsSuccess);
        Assert.Equal(creator, schedule.CreatedByUserId);
        Assert.Equal(successor, schedule.RunAsUserId);
        Assert.Equal(successor, schedule.EffectiveRunAsUserId);
        Assert.False(schedule.CreatorCanViewAllCustomers);
        Assert.Equal(ScheduleStatus.Paused, schedule.Status);
    }

    [Fact]
    public void A_closed_schedule_or_an_empty_successor_is_not_handed_over()
    {
        var creator = Guid.NewGuid();
        var schedule = CampaignSchedule
            .CreateOneTime(Tenant, Campaign, DateTime.UtcNow, [], createdByUserId: creator)
            .Value;

        Assert.Equal(CampaignScheduleErrors.SuccessorRequired, schedule.HandOverOnOffboarding(Guid.Empty, true).Error);
        schedule.MarkFired(Guid.NewGuid(), DateTime.UtcNow);
        Assert.Equal(
            CampaignScheduleErrors.InvalidTransition,
            schedule.HandOverOnOffboarding(Guid.NewGuid(), true).Error
        );
        Assert.Equal(creator, schedule.EffectiveRunAsUserId);
    }

    [Fact]
    public void Pausing_on_offboarding_pauses_an_active_schedule_and_leaves_a_paused_one_as_is()
    {
        var active = CampaignSchedule.CreateOneTime(Tenant, Campaign, DateTime.UtcNow.AddDays(1), []).Value;
        var paused = CampaignSchedule.CreateOneTime(Tenant, Campaign, DateTime.UtcNow.AddDays(1), []).Value;
        paused.Pause();
        var cancelled = CampaignSchedule.CreateOneTime(Tenant, Campaign, DateTime.UtcNow.AddDays(1), []).Value;
        cancelled.Cancel();

        Assert.True(active.PauseOnOffboarding().IsSuccess);
        Assert.True(paused.PauseOnOffboarding().IsSuccess);
        Assert.Equal(CampaignScheduleErrors.InvalidTransition, cancelled.PauseOnOffboarding().Error);

        Assert.Equal(ScheduleStatus.Paused, active.Status);
        Assert.Equal(ScheduleStatus.Paused, paused.Status);
        Assert.Equal(ScheduleStatus.Cancelled, cancelled.Status);
    }

    [Fact]
    public void Resuming_taking_over_fires_as_the_actor_with_their_visibility_and_keeps_the_creator()
    {
        var creator = Guid.NewGuid();
        var actor = Guid.NewGuid();
        var schedule = CampaignSchedule
            .CreateOneTime(Tenant, Campaign, DateTime.UtcNow.AddDays(1), [], createdByUserId: creator)
            .Value;
        schedule.Pause();

        var result = schedule.ResumeTakingOver(actor, actorCanViewAllCustomers: false);

        Assert.True(result.IsSuccess);
        Assert.Equal(ScheduleStatus.Active, schedule.Status);
        Assert.Equal(creator, schedule.CreatedByUserId);
        Assert.Equal(actor, schedule.EffectiveRunAsUserId);
        Assert.False(schedule.CreatorCanViewAllCustomers);
    }

    [Fact]
    public void Resuming_taking_over_needs_a_paused_schedule_and_an_actor()
    {
        var creator = Guid.NewGuid();
        var schedule = CampaignSchedule
            .CreateOneTime(Tenant, Campaign, DateTime.UtcNow.AddDays(1), [], createdByUserId: creator)
            .Value;

        Assert.Equal(CampaignScheduleErrors.NotPaused, schedule.ResumeTakingOver(Guid.NewGuid(), true).Error);
        schedule.Pause();
        Assert.Equal(CampaignScheduleErrors.SuccessorRequired, schedule.ResumeTakingOver(Guid.Empty, true).Error);
        Assert.Equal(ScheduleStatus.Paused, schedule.Status);
        Assert.Equal(creator, schedule.EffectiveRunAsUserId);
    }

    [Fact]
    public void HoldsLease_DifferentTokenOrSlot_ReturnsFalse()
    {
        var slot = DateTime.UtcNow.AddMinutes(-1);
        var schedule = CampaignSchedule
            .CreateRecurring(Tenant, Campaign, slot, RecurrenceFrequency.Hourly, null, [])
            .Value;
        var tokenA = ScheduleLease.Take(schedule, DateTime.UtcNow.AddMinutes(2));

        Assert.True(schedule.HoldsLease(tokenA, slot));
        Assert.False(schedule.HoldsLease(Guid.NewGuid(), slot));
        Assert.False(schedule.HoldsLease(tokenA, slot.AddMinutes(1)));
    }

    [Fact]
    public void MarkFired_RunAlreadyTerminal_DoesNotHoldActiveRun()
    {
        var slot = DateTime.UtcNow.AddMinutes(-1);
        var schedule = CampaignSchedule
            .CreateRecurring(Tenant, Campaign, slot, RecurrenceFrequency.Hourly, null, [])
            .Value;
        var now = DateTime.UtcNow;

        schedule.MarkFired(Guid.NewGuid(), now, runIsTerminal: true);

        Assert.Null(schedule.ActiveRunId);
        Assert.True(schedule.NextFireAtUtc > now);
        Assert.True(schedule.IsClaimable(schedule.NextFireAtUtc!.Value));
    }
}
