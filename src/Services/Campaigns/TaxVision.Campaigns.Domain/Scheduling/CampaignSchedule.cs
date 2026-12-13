using BuildingBlocks.Domain;
using BuildingBlocks.Results;
using BuildingBlocks.TimeZones;
using TaxVision.Campaigns.Domain.Campaigns;
using TaxVision.Campaigns.Domain.FreeChannels;

namespace TaxVision.Campaigns.Domain.Scheduling;

public enum ScheduleKind
{
    OneTime = 0,
    Recurring = 1,
}

public enum ScheduleStatus
{
    Active = 0,
    Paused = 1,
    Cancelled = 2,
    Completed = 3,
}

/// <summary>CMP-19: por qué está pausado. Null en los pausados antes de este campo.</summary>
public enum SchedulePauseReason
{
    ByUser,
    WalletUnavailable,
    OwnerOffboarded,
    MissedSlot,
    InsufficientFunds,
}

/// <summary>
/// Aggregate root del <b>agendado</b> de una campaña (SendMode Scheduled/Recurring — <c>State_Machines.md</c>).
/// Cada disparo crea un <c>CampaignRun</c> inmutable nuevo; el schedule NO ejecuta, solo dice "cuándo" y
/// "a qué audiencia" (ids de ContactList). Durable + con lease (no poll-sin-lease, anti-patrón legado).
/// Políticas: <b>misfire=coalesce</b> (dispara una vez y avanza al próximo slot futuro), <b>overlap=skip</b>
/// (no dispara si hay un run activo; se libera al consumir <c>run.completed</c>). SIN dinero.
/// Nota: recurrencia por intervalo (minutos) en este slice; cron/zona horaria/DST = refinamiento posterior.
/// </summary>
public sealed class CampaignSchedule : TenantEntity
{
    private CampaignSchedule() { }

    public Guid CampaignId { get; private set; }
    public ScheduleKind Kind { get; private set; }
    public ScheduleStatus Status { get; private set; }

    /// <summary>Próximo disparo (UTC). Null cuando está Completed/Cancelled.</summary>
    public DateTime? NextFireAtUtc { get; private set; }

    /// <summary>Intervalo de recurrencia en minutos (solo Recurring).</summary>
    public int? IntervalMinutes { get; private set; }

    /// <summary>Audiencia a resolver en cada disparo: ids de ContactList, CSV. Vacío = sin listas.</summary>
    public string ContactListIdsCsv { get; private set; } = string.Empty;

    /// <summary>Si true, cada disparo suma también los clientes activos del directorio de Customer (M2M).</summary>
    public bool IncludeCustomers { get; private set; }

    /// <summary>Clientes SELECCIONADOS a incluir en cada disparo (ids de Customer, CSV). No vacío ⇒ solo esos;
    /// vacío ⇒ según <see cref="IncludeCustomers"/>. La selección se congela al agendar.</summary>
    public string CustomerIdsCsv { get; private set; } = string.Empty;

    /// <summary>Frecuencia del recurrente (null en OneTime). Define cómo se calcula el próximo disparo.</summary>
    public RecurrenceFrequency? Frequency { get; private set; }

    /// <summary>Fin por fecha: cuando el próximo disparo caería después de este instante, el schedule se
    /// completa. Null = sin fecha de fin.</summary>
    public DateTime? EndsAtUtc { get; private set; }

    /// <summary>Fin por cantidad: tras <see cref="MaxOccurrences"/> disparos, se completa. Null = sin tope.</summary>
    public int? MaxOccurrences { get; private set; }

    /// <summary>Disparos ya realizados (para el tope por cantidad).</summary>
    public int OccurrenceCount { get; private set; }

    public DateTime? LastFiredAtUtc { get; private set; }

    // Ancla civil (P10): diario, semanal y mensual avanzan en hora local de la oficina. Null = agendado sin ancla
    // todavía (avanza como antes hasta que dispare y la tome).
    public string? TimeZoneId { get; private set; }
    public TimeOnly? LocalTimeOfDay { get; private set; }
    public int? AnchorDay { get; private set; }

    /// <summary>Slot diferido por la ventana de SMS (P12): no se reclama antes de este instante. El slot no cambia.</summary>
    public DateTime? DeferredUntilUtc { get; private set; }

    /// <summary>Difiere el slot actual hasta <paramref name="untilUtc"/> y suelta el lease; el agendado sigue su ritmo.</summary>
    public void DeferTo(DateTime untilUtc)
    {
        DeferredUntilUtc = untilUtc;
        ClearLease();
        Touch();
    }

    /// <summary>
    /// Toma el ancla civil de su próximo envío en la zona de la oficina (P10). Solo diario/semanal/mensual y una sola
    /// vez; sin zona conocida (UTC de respaldo) espera a la próxima.
    /// </summary>
    public void AnchorToOfficeZone(ResolvedTimeZone officeZone)
    {
        if (TimeZoneId is not null || officeZone.IsFallback || NextFireAtUtc is not { } next || !IsCalendarRecurrence)
            return;

        var local = TimeZoneInfo.ConvertTimeFromUtc(DateTime.SpecifyKind(next, DateTimeKind.Utc), officeZone.Zone);
        TimeZoneId = officeZone.Id;
        LocalTimeOfDay = TimeOnly.FromDateTime(local);
        AnchorDay = local.Day;
        Touch();
    }

    private bool IsCalendarRecurrence =>
        Kind == ScheduleKind.Recurring
        && Frequency is RecurrenceFrequency.Daily or RecurrenceFrequency.Weekly or RecurrenceFrequency.Monthly;

    /// <summary>Run en vuelo del último disparo (guard de solape). Se limpia al consumir <c>run.completed</c>.</summary>
    public Guid? ActiveRunId { get; private set; }

    // Lease de claim (concurrencia entre instancias del scheduler): token único por claim + expiración.
    public Guid? LeaseToken { get; private set; }
    public DateTime? LeasedUntilUtc { get; private set; }

    /// <summary>
    /// Quién agendó la campaña, y si en ese momento podía ver a TODOS los clientes de la oficina
    /// (<c>customers.view_all</c>).
    ///
    /// <para>
    /// A1 — el scheduler es un actor de sistema, así que disparaba cada corrida con la visibilidad
    /// abierta: un preparador que solo ve sus clientes asignados agendaba una campaña y el envío salía a
    /// la cartera completa de la oficina. La decisión de audiencia se toma al agendar; el disparo solo la
    /// ejecuta, así que la visibilidad se congela acá.
    /// </para>
    /// <para>
    /// <c>CreatorCanViewAllCustomers</c> es <c>true</c> para los schedules creados antes de esta fase: no
    /// hay forma de saber qué veía su creador, y asumir lo contrario cambiaría a quién se le envía un
    /// correo ya agendado (§R.7 del plan).
    /// </para>
    /// <para>
    /// Si quien dispara es retirado, el agendado pasa al sucesor (<see cref="RunAsUserId"/>) y
    /// <c>CreatorCanViewAllCustomers</c> pasa a ser la visibilidad del sucesor. <c>CreatedByUserId</c> no
    /// cambia nunca: es la procedencia.
    /// </para>
    /// </summary>
    [UserReference(
        UserReferenceKind.ActiveWork,
        HandledBy = "CampaignSchedulesUserOffboardedConsumer",
        Note = "No se reescribe: el retiro fija RunAsUserId."
    )]
    public Guid? CreatedByUserId { get; private set; }
    public bool CreatorCanViewAllCustomers { get; private set; } = true;

    /// <summary>
    /// Sucesor que heredó el agendado al retirarse quien disparaba, o quien lo reanudó cuando el anterior ya
    /// no podía enviar. Null = dispara el creador.
    /// </summary>
    [UserReference(UserReferenceKind.ActiveWork, HandledBy = "CampaignSchedulesUserOffboardedConsumer")]
    public Guid? RunAsUserId { get; private set; }

    /// <summary>En nombre de quién (y con su visibilidad) dispara el scheduler.</summary>
    public Guid? EffectiveRunAsUserId => RunAsUserId ?? CreatedByUserId;

    public DateTime CreatedAtUtc { get; private set; }
    public DateTime UpdatedAtUtc { get; private set; }

    /// <summary>Concurrencia optimista: scheduler, consumers y la oficina escriben el mismo agendado.</summary>
    public byte[] RowVersion { get; private set; } = default!;

    public static Result<CampaignSchedule> CreateOneTime(
        Guid tenantId,
        Guid campaignId,
        DateTime runAtUtc,
        IReadOnlyCollection<Guid> contactListIds,
        bool includeCustomers = false,
        Guid? createdByUserId = null,
        bool creatorCanViewAllCustomers = true,
        IReadOnlyCollection<Guid>? customerIds = null
    )
    {
        var guard = BaseGuards(tenantId, campaignId);
        if (guard.IsFailure)
            return Result.Failure<CampaignSchedule>(guard.Error);
        if (runAtUtc == default)
            return Result.Failure<CampaignSchedule>(CampaignScheduleErrors.RunAtRequired);

        return Result.Success(
            New(
                tenantId,
                campaignId,
                ScheduleKind.OneTime,
                runAtUtc,
                null,
                contactListIds,
                includeCustomers,
                createdByUserId,
                creatorCanViewAllCustomers,
                customerIds
            )
        );
    }

    /// <summary>
    /// Crea un schedule recurrente con frecuencia nombrada (Hourly/Daily/Weekly/Monthly) o
    /// <see cref="RecurrenceFrequency.Custom"/> (que usa <paramref name="intervalMinutes"/>). El fin es
    /// opcional y por lo que ocurra primero: fecha (<paramref name="endsAtUtc"/>) o cantidad
    /// (<paramref name="maxOccurrences"/>). <paramref name="freeChannels"/>: los canales de la campaña a los que se aplica
    /// la recurrencia mínima de Push e In-App (CMP-016, <paramref name="minimumRecurrence"/> de la política; 24 h si
    /// no viene); None no la aplica.
    /// </summary>
    public static Result<CampaignSchedule> CreateRecurring(
        Guid tenantId,
        Guid campaignId,
        DateTime firstRunAtUtc,
        RecurrenceFrequency frequency,
        int? intervalMinutes,
        IReadOnlyCollection<Guid> contactListIds,
        bool includeCustomers = false,
        Guid? createdByUserId = null,
        bool creatorCanViewAllCustomers = true,
        IReadOnlyCollection<Guid>? customerIds = null,
        DateTime? endsAtUtc = null,
        int? maxOccurrences = null,
        CampaignChannel freeChannels = CampaignChannel.None,
        MinimumRecurrence? minimumRecurrence = null
    )
    {
        var guard = BaseGuards(tenantId, campaignId);
        if (guard.IsFailure)
            return Result.Failure<CampaignSchedule>(guard.Error);
        if (firstRunAtUtc == default)
            return Result.Failure<CampaignSchedule>(CampaignScheduleErrors.RunAtRequired);
        // Custom necesita un intervalo en minutos explícito; los presets nombrados lo ignoran.
        if (frequency == RecurrenceFrequency.Custom && (intervalMinutes is null || intervalMinutes <= 0))
            return Result.Failure<CampaignSchedule>(CampaignScheduleErrors.IntervalInvalid);
        var minimum = minimumRecurrence ?? MinimumRecurrence.Default;
        if (minimum.IsViolatedBy(frequency, intervalMinutes, freeChannels))
            return Result.Failure<CampaignSchedule>(CampaignScheduleErrors.IntervalTooShortFor(minimum));
        if (endsAtUtc is { } ends && ends <= firstRunAtUtc)
            return Result.Failure<CampaignSchedule>(CampaignScheduleErrors.EndBeforeStart);
        if (maxOccurrences is { } max && max <= 0)
            return Result.Failure<CampaignSchedule>(CampaignScheduleErrors.MaxOccurrencesInvalid);

        // Para presets nombrados no persistimos IntervalMinutes (el cálculo es por calendario).
        var persistedInterval = frequency == RecurrenceFrequency.Custom ? intervalMinutes : null;

        return Result.Success(
            New(
                tenantId,
                campaignId,
                ScheduleKind.Recurring,
                firstRunAtUtc,
                persistedInterval,
                contactListIds,
                includeCustomers,
                createdByUserId,
                creatorCanViewAllCustomers,
                customerIds,
                frequency,
                endsAtUtc,
                maxOccurrences
            )
        );
    }

    public SchedulePauseReason? PauseReason { get; private set; }

    public Result Pause(SchedulePauseReason reason = SchedulePauseReason.ByUser)
    {
        if (Status != ScheduleStatus.Active)
            return Result.Failure(CampaignScheduleErrors.NotActive);
        Status = ScheduleStatus.Paused;
        PauseReason = reason;
        Touch();
        return Result.Success();
    }

    /// <summary>Venció cuando la oficina no podía enviar: no sale tarde por su cuenta; la oficina la reanuda.</summary>
    public Result PauseForMissedSlot()
    {
        var paused = Pause(SchedulePauseReason.MissedSlot);
        if (paused.IsSuccess)
            ClearLease();
        return paused;
    }

    public Result Resume(DateTime? nowUtc = null)
    {
        if (Status != ScheduleStatus.Paused)
            return Result.Failure(CampaignScheduleErrors.NotPaused);
        RetryUnfundedSlot(nowUtc ?? DateTime.UtcNow);
        Status = ScheduleStatus.Active;
        PauseReason = null;
        Touch();
        return Result.Success();
    }

    /// <summary>PW-06 (D-39): hasta cuándo sale sola si la oficina recarga.</summary>
    public static readonly TimeSpan FundsResumeWindow = TimeSpan.FromDays(7);

    /// <summary>Cuándo se pausó por falta de saldo. Null si no está pausado por eso.</summary>
    public DateTime? FundsPausedAtUtc { get; private set; }

    /// <summary>Horario original del envío que no salió por saldo: el recurrente sigue su calendario desde ahí.</summary>
    public DateTime? UnfundedSlotUtc { get; private set; }

    /// <summary>Sin saldo para este envío: queda en pausa, sin darlo por enviado ni saltarlo.</summary>
    public Result PauseForInsufficientFunds(DateTime nowUtc) =>
        PauseUnfunded(SchedulePauseReason.InsufficientFunds, nowUtc);

    /// <summary>PW-28: TaxOffix congeló el monedero. Una recarga no la reanuda; la oficina sí.</summary>
    public Result PauseForFrozenWallet(DateTime nowUtc) => PauseUnfunded(SchedulePauseReason.WalletUnavailable, nowUtc);

    private Result PauseUnfunded(SchedulePauseReason reason, DateTime nowUtc)
    {
        var paused = Pause(reason);
        if (paused.IsFailure)
            return paused;

        FundsPausedAtUtc = nowUtc;
        ClearLease();
        return Result.Success();
    }

    /// <summary>La oficina recargó: si la pausa por saldo tiene 7 días o menos, sale ahora.</summary>
    public Result ResumeAfterTopUp(DateTime nowUtc)
    {
        if (
            Status != ScheduleStatus.Paused
            || PauseReason != SchedulePauseReason.InsufficientFunds
            || FundsPausedAtUtc is not { } pausedAt
            || nowUtc - pausedAt > FundsResumeWindow
        )
            return Result.Failure(CampaignScheduleErrors.NotPaused);

        return Resume(nowUtc);
    }

    /// <summary>
    /// Reanuda en nombre de quien reanuda porque el ejecutor actual ya no puede enviar (retirado o sin
    /// permiso): de acá en más dispara como el actor y con SU visibilidad de clientes, igual que al agendar.
    /// </summary>
    public Result ResumeTakingOver(Guid actorUserId, bool actorCanViewAllCustomers)
    {
        if (actorUserId == Guid.Empty)
            return Result.Failure(CampaignScheduleErrors.SuccessorRequired);
        if (Status != ScheduleStatus.Paused)
            return Result.Failure(CampaignScheduleErrors.NotPaused);

        RetryUnfundedSlot(DateTime.UtcNow);
        RunAsUserId = actorUserId;
        CreatorCanViewAllCustomers = actorCanViewAllCustomers;
        Status = ScheduleStatus.Active;
        PauseReason = null;
        Touch();
        return Result.Success();
    }

    // El run sin saldo ya se rechazó: el envío sale como uno nuevo, con la audiencia (y las bajas) de este momento.
    private void RetryUnfundedSlot(DateTime nowUtc)
    {
        if (FundsPausedAtUtc is null)
            return;

        FundsPausedAtUtc = null;
        if (NextFireAtUtc is { } slot && slot <= nowUtc)
        {
            UnfundedSlotUtc ??= slot;
            NextFireAtUtc = nowUtc;
        }
    }

    public Result Cancel()
    {
        if (Status is ScheduleStatus.Cancelled or ScheduleStatus.Completed)
            return Result.Failure(CampaignScheduleErrors.InvalidTransition);
        Status = ScheduleStatus.Cancelled;
        NextFireAtUtc = null;
        ClearLease();
        Touch();
        return Result.Success();
    }

    /// <summary>
    /// Quien disparaba fue retirado y hay sucesor elegible: de acá en más dispara en nombre del sucesor y
    /// con SU visibilidad de clientes. Solo agendados vivos (Active/Paused); el estado no cambia.
    /// </summary>
    public Result HandOverOnOffboarding(Guid successorUserId, bool successorCanViewAllCustomers)
    {
        if (successorUserId == Guid.Empty)
            return Result.Failure(CampaignScheduleErrors.SuccessorRequired);
        if (!IsOpen)
            return Result.Failure(CampaignScheduleErrors.InvalidTransition);

        RunAsUserId = successorUserId;
        CreatorCanViewAllCustomers = successorCanViewAllCustomers;
        Touch();
        return Result.Success();
    }

    /// <summary>
    /// Quien disparaba fue retirado y no hay sucesor elegible: se pausa para que no siga disparando en su
    /// nombre ni gastando saldo; un admin decide si lo reanuda. Uno ya pausado queda igual, salvo el que espera una
    /// recarga: ya no sale solo.
    /// </summary>
    public Result PauseOnOffboarding()
    {
        if (!IsOpen)
            return Result.Failure(CampaignScheduleErrors.InvalidTransition);
        if (Status == ScheduleStatus.Paused && PauseReason != SchedulePauseReason.InsufficientFunds)
            return Result.Success();

        Status = ScheduleStatus.Paused;
        PauseReason = SchedulePauseReason.OwnerOffboarded;
        Touch();
        return Result.Success();
    }

    /// <summary>Vivo: todavía puede disparar (Active) o reanudarse (Paused).</summary>
    public bool IsOpen => Status is ScheduleStatus.Active or ScheduleStatus.Paused;

    /// <summary>
    /// Registra un disparo: guarda el run activo (guard de solape) y avanza. OneTime → Completed; Recurring
    /// → próximo slot FUTURO (coalescing de slots perdidos = misfire). Libera el lease.
    /// </summary>
    public void MarkFired(Guid runId, DateTime nowUtc, bool runIsTerminal = false)
    {
        LastFiredAtUtc = nowUtc;
        DeferredUntilUtc = null;
        // Sin run, o run que ya cerró al arrancar (todo Skipped): no activar el guard de solape, porque su
        // run.completed ya salió y el agendado quedaría esperando para siempre.
        if (runId != Guid.Empty && !runIsTerminal)
            ActiveRunId = runId;

        OccurrenceCount++;

        if (Kind == ScheduleKind.OneTime)
        {
            Status = ScheduleStatus.Completed;
            NextFireAtUtc = null;
        }
        else if (MaxOccurrences is { } max && OccurrenceCount >= max)
        {
            // Tope por cantidad alcanzado.
            Status = ScheduleStatus.Completed;
            NextFireAtUtc = null;
        }
        else
        {
            var next = ComputeNextFuture(UnfundedSlotUtc ?? NextFireAtUtc ?? nowUtc, nowUtc);
            // Fin por fecha: si el próximo slot cae después del fin, no quedan más disparos.
            if (EndsAtUtc is { } ends && next > ends)
            {
                Status = ScheduleStatus.Completed;
                NextFireAtUtc = null;
            }
            else
            {
                NextFireAtUtc = next;
            }
        }

        UnfundedSlotUtc = null;
        ClearLease();
        Touch();
    }

    /// <summary>Libera el guard de solape cuando el run correspondiente terminó.</summary>
    public void ReleaseActiveRun(Guid runId)
    {
        if (ActiveRunId == runId)
        {
            ActiveRunId = null;
            Touch();
        }
    }

    /// <summary>Marca el claim (lease) tomado por el scheduler; usado por el repo tras el UPDATE atómico.</summary>
    public bool IsClaimable(DateTime nowUtc) =>
        Status == ScheduleStatus.Active
        && NextFireAtUtc is { } next
        && next <= nowUtc
        && ActiveRunId is null
        && (DeferredUntilUtc is null || DeferredUntilUtc <= nowUtc)
        && (LeasedUntilUtc is null || LeasedUntilUtc < nowUtc);

    /// <summary>
    /// Este claim sigue siendo el dueño del slot: nadie más lo tomó ni el usuario lo cambió desde el claim.
    /// </summary>
    public bool HoldsLease(Guid leaseToken, DateTime slotUtc) =>
        Status == ScheduleStatus.Active && LeaseToken == leaseToken && NextFireAtUtc == slotUtc;

    public IReadOnlyList<Guid> ContactListIds() => ParseCsvGuids(ContactListIdsCsv);

    public IReadOnlyList<Guid> CustomerIds() => ParseCsvGuids(CustomerIdsCsv);

    private static IReadOnlyList<Guid> ParseCsvGuids(string csv) =>
        string.IsNullOrWhiteSpace(csv)
            ? []
            : csv.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
                .Select(s => Guid.TryParse(s, out var g) ? g : Guid.Empty)
                .Where(g => g != Guid.Empty)
                .ToList();

    private void ClearLease()
    {
        LeaseToken = null;
        LeasedUntilUtc = null;
    }

    private DateTime ComputeNextFuture(DateTime from, DateTime nowUtc)
    {
        var next = Advance(from);
        // Coalesce: si se perdieron varios slots (servicio caído), no dispares uno por cada uno — salta al próximo futuro.
        while (next <= nowUtc)
            next = Advance(next);
        return next;
    }

    /// <summary>Avanza un instante al siguiente slot según la frecuencia. Monthly usa calendario
    /// (mismo día del mes siguiente, con clamp de fin de mes); Custom/legacy usan IntervalMinutes.</summary>
    private DateTime Advance(DateTime from) =>
        CivilAdvance(from)
        ?? Frequency switch
        {
            RecurrenceFrequency.Hourly => from.AddHours(1),
            RecurrenceFrequency.Daily => from.AddDays(1),
            RecurrenceFrequency.Weekly => from.AddDays(7),
            RecurrenceFrequency.Monthly => from.AddMonths(1),
            // Custom, o schedules legacy sin Frequency: por intervalo en minutos.
            _ => from.AddMinutes(IntervalMinutes ?? 0),
        };

    // Con ancla: el día siguiente (o la semana / el mes) a la misma hora local; mensual recorta a fin de mes y vuelve
    // al día ancla. Una hora que no existe (salto del horario de verano) se corre hacia adelante.
    private DateTime? CivilAdvance(DateTime from)
    {
        if (TimeZoneId is null || LocalTimeOfDay is not { } time || !IsCalendarRecurrence)
            return null;

        var zone = ResolvedTimeZone.Resolve(TimeZoneId);
        var day = CivilDate.Of(from, zone);
        var nextDay = Frequency switch
        {
            RecurrenceFrequency.Daily => day.AddDays(1),
            RecurrenceFrequency.Weekly => day.AddDays(7),
            _ => NextMonthlyDay(day),
        };
        return WallTime.ToUtc(nextDay, time, zone, NonexistentTimePolicy.ShiftForward).Value;
    }

    private DateOnly NextMonthlyDay(DateOnly day)
    {
        var month = new DateOnly(day.Year, day.Month, 1).AddMonths(1);
        var anchor = AnchorDay ?? day.Day;
        return new DateOnly(month.Year, month.Month, Math.Min(anchor, DateTime.DaysInMonth(month.Year, month.Month)));
    }

    private static Result BaseGuards(Guid tenantId, Guid campaignId)
    {
        if (tenantId == Guid.Empty)
            return Result.Failure(CampaignScheduleErrors.TenantRequired);
        if (campaignId == Guid.Empty)
            return Result.Failure(CampaignScheduleErrors.CampaignRequired);
        return Result.Success();
    }

    private static CampaignSchedule New(
        Guid tenantId,
        Guid campaignId,
        ScheduleKind kind,
        DateTime nextFireAtUtc,
        int? intervalMinutes,
        IReadOnlyCollection<Guid> contactListIds,
        bool includeCustomers,
        Guid? createdByUserId,
        bool creatorCanViewAllCustomers,
        IReadOnlyCollection<Guid>? customerIds,
        RecurrenceFrequency? frequency = null,
        DateTime? endsAtUtc = null,
        int? maxOccurrences = null
    )
    {
        var now = DateTime.UtcNow;
        var schedule = new CampaignSchedule
        {
            Id = Guid.NewGuid(),
            CampaignId = campaignId,
            Kind = kind,
            Status = ScheduleStatus.Active,
            NextFireAtUtc = nextFireAtUtc,
            IntervalMinutes = intervalMinutes,
            Frequency = frequency,
            EndsAtUtc = endsAtUtc,
            MaxOccurrences = maxOccurrences,
            OccurrenceCount = 0,
            ContactListIdsCsv = string.Join(",", contactListIds.Where(g => g != Guid.Empty).Distinct()),
            IncludeCustomers = includeCustomers,
            CustomerIdsCsv = string.Join(",", (customerIds ?? []).Where(g => g != Guid.Empty).Distinct()),
            CreatedByUserId = createdByUserId,
            CreatorCanViewAllCustomers = creatorCanViewAllCustomers,
            CreatedAtUtc = now,
            UpdatedAtUtc = now,
        };
        schedule.SetTenant(tenantId);
        return schedule;
    }

    private void Touch() => UpdatedAtUtc = DateTime.UtcNow;
}
