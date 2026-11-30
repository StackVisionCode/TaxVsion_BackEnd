using BuildingBlocks.Domain;
using BuildingBlocks.Results;
using TaxVision.Campaigns.Domain.Campaigns;

namespace TaxVision.Campaigns.Domain.ChannelControl;

/// <summary>
/// CMP-019: restricción del canal Push o In-App de una oficina (una fila por oficina y canal). Guarda solo los estados
/// que no salen de la cuota; cada transición queda en el historial con actor y motivo. Bloquear un canal no toca los
/// demás ni el resto de la oficina.
/// </summary>
public sealed class CampaignChannelControl : AggregateRoot
{
    public static readonly TimeSpan SignalThrottle = TimeSpan.FromHours(24);
    public static readonly TimeSpan SignalRepeatWindow = TimeSpan.FromDays(7);

    private readonly List<CampaignChannelControlHistoryEntry> _history = [];

    private CampaignChannelControl() { }

    public CampaignChannel Channel { get; private set; }
    public CampaignChannelState State { get; private set; }
    public string? ReasonCode { get; private set; }
    public string? ReasonNote { get; private set; }
    public DateTime? BlockedUntilUtc { get; private set; }

    /// <summary><c>System</c> o el id del PlatformAdmin que hizo el último cambio.</summary>
    public string SetBy { get; private set; } = default!;
    public DateTime SetAtUtc { get; private set; }

    // Última señal automática: un mismo run no cuenta dos veces y la segunda en 7 días suspende.
    public Guid? LastSignalRunId { get; private set; }
    public DateTime? LastSignalAtUtc { get; private set; }

    public byte[] RowVersion { get; private set; } = default!;

    public IReadOnlyCollection<CampaignChannelControlHistoryEntry> History => _history.AsReadOnly();

    public static Result<CampaignChannelControl> Open(Guid tenantId, CampaignChannel channel, DateTime nowUtc)
    {
        if (tenantId == Guid.Empty)
            return Result.Failure<CampaignChannelControl>(CampaignChannelControlErrors.TenantRequired);
        if (channel is not (CampaignChannel.Push or CampaignChannel.InApp))
            return Result.Failure<CampaignChannelControl>(CampaignChannelControlErrors.ChannelNotControlled);

        var control = new CampaignChannelControl
        {
            Id = Guid.NewGuid(),
            Channel = channel,
            State = CampaignChannelState.Available,
            SetBy = ChannelControlActor.System.Value,
            SetAtUtc = nowUtc,
        };
        control.SetTenant(tenantId);
        return Result.Success(control);
    }

    /// <summary>El estado guardado, salvo una restricción temporal vencida, que ya no rige.</summary>
    public CampaignChannelState EffectiveState(DateTime nowUtc) =>
        State == CampaignChannelState.TemporarilyThrottled && BlockedUntilUtc <= nowUtc
            ? CampaignChannelState.Available
            : State;

    public bool BlocksNewRuns(DateTime nowUtc) =>
        EffectiveState(nowUtc)
            is CampaignChannelState.TemporarilyThrottled
                or CampaignChannelState.SuspendedForAbuse
                or CampaignChannelState.AdministrativelyDisabled;

    /// <summary>Restricción temporal hasta <paramref name="untilUtc"/>; no rebaja una suspensión ni un apagado.</summary>
    public Result Throttle(
        ChannelControlReason reason,
        DateTime untilUtc,
        ChannelControlActor actor,
        DateTime nowUtc,
        Guid? runId = null
    )
    {
        if (untilUtc <= nowUtc)
            return Result.Failure(CampaignChannelControlErrors.ThrottleEndInPast);
        if (State is CampaignChannelState.SuspendedForAbuse or CampaignChannelState.AdministrativelyDisabled)
            return Result.Failure(CampaignChannelControlErrors.InvalidTransition);
        return MoveTo(CampaignChannelState.TemporarilyThrottled, reason, untilUtc, actor, nowUtc, runId);
    }

    /// <summary>Abuso confirmado o repetido: sin fin; solo lo levanta un PlatformAdmin con motivo.</summary>
    public Result SuspendForAbuse(
        ChannelControlReason reason,
        ChannelControlActor actor,
        DateTime nowUtc,
        Guid? runId = null
    ) =>
        State == CampaignChannelState.SuspendedForAbuse
            ? Result.Failure(CampaignChannelControlErrors.InvalidTransition)
            : MoveTo(CampaignChannelState.SuspendedForAbuse, reason, null, actor, nowUtc, runId);

    /// <summary>TaxOffix apaga el canal de la oficina (queja, petición de la oficina).</summary>
    public Result DisableAdministratively(ChannelControlReason reason, ChannelControlActor actor, DateTime nowUtc) =>
        State == CampaignChannelState.AdministrativelyDisabled
            ? Result.Failure(CampaignChannelControlErrors.InvalidTransition)
            : MoveTo(CampaignChannelState.AdministrativelyDisabled, reason, null, actor, nowUtc, null);

    /// <summary>Levanta la restricción guardada (también una temporal vencida). Siempre con motivo.</summary>
    public Result Recover(ChannelControlReason reason, ChannelControlActor actor, DateTime nowUtc) =>
        State == CampaignChannelState.Available
            ? Result.Failure(CampaignChannelControlErrors.NotBlocked)
            : MoveTo(CampaignChannelState.Available, reason, null, actor, nowUtc, null);

    /// <summary>
    /// Señal de tokens inválidos de un run: restricción de 24 h, o suspensión si ya hubo otra en 7 días. El mismo run
    /// repetido no cuenta; un canal ya suspendido o apagado no cambia.
    /// </summary>
    public Result ApplyInvalidTokenSignal(Guid runId, DateTime nowUtc)
    {
        if (LastSignalRunId == runId)
            return Result.Success();

        var repeated = LastSignalAtUtc is { } last && nowUtc - last < SignalRepeatWindow;
        LastSignalRunId = runId;
        LastSignalAtUtc = nowUtc;
        if (State is CampaignChannelState.SuspendedForAbuse or CampaignChannelState.AdministrativelyDisabled)
            return Result.Success();

        return repeated
            ? SuspendForAbuse(ChannelControlReason.InvalidTokensRepeated, ChannelControlActor.System, nowUtc, runId)
            : Throttle(
                ChannelControlReason.InvalidTokens,
                nowUtc.Add(SignalThrottle),
                ChannelControlActor.System,
                nowUtc,
                runId
            );
    }

    private Result MoveTo(
        CampaignChannelState to,
        ChannelControlReason reason,
        DateTime? untilUtc,
        ChannelControlActor actor,
        DateTime nowUtc,
        Guid? runId
    )
    {
        var from = State;
        State = to;
        ReasonCode = reason.Code;
        ReasonNote = reason.Note;
        BlockedUntilUtc = untilUtc;
        SetBy = actor.Value;
        SetAtUtc = nowUtc;
        _history.Add(CampaignChannelControlHistoryEntry.Record(this, from, reason, actor, nowUtc, runId));
        return Result.Success();
    }
}
