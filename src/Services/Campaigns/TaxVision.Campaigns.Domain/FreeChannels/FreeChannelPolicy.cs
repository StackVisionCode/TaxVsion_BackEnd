using BuildingBlocks.Domain;
using BuildingBlocks.Results;

namespace TaxVision.Campaigns.Domain.FreeChannels;

/// <summary>
/// Política antiabuso de Push e In-App para toda la plataforma (una sola fila, sin oficina). Es de Campaigns porque
/// Campaigns aplica estas reglas; no es un derecho comercial. La cambia PlatformAdmin sin redesplegar: un método con
/// nombre por valor, siempre con motivo, que deja historial y un evento. La concurrencia de runs no está aquí (PB2 la
/// lleva a la foto de derechos).
/// </summary>
public sealed class FreeChannelPolicy : TenantlessAggregateRoot
{
    public const int MaxReasonLength = 500;

    /// <summary>Id de la única fila.</summary>
    public static readonly Guid GlobalId = new("f7ee0c4a-5b1e-4c0d-9a77-00000000f7ee");

    private readonly List<FreeChannelPolicyChange> _changes = [];

    private FreeChannelPolicy() { }

    public FreeChannelsMode Mode { get; private set; }
    public int PushPerDay { get; private set; }
    public int PushPerSevenDays { get; private set; }
    public int InAppPerDay { get; private set; }
    public int InAppPerSevenDays { get; private set; }
    public TimeOnly PushQuietHoursStart { get; private set; }
    public TimeOnly PushQuietHoursEnd { get; private set; }
    public int MinimumRecurrenceHours { get; private set; }
    public int DeviceFreshnessDays { get; private set; }
    public bool InvalidTokenSignalEnabled { get; private set; }

    /// <summary>Interruptores de canal de toda la plataforma; encendidos hasta que PlatformAdmin los apague.</summary>
    public bool PushEnabled { get; private set; }

    public bool InAppEnabled { get; private set; }
    public DateTime UpdatedAtUtc { get; private set; }

    [UserReference(UserReferenceKind.Provenance)]
    public Guid UpdatedBy { get; private set; }

    /// <summary>Concurrencia optimista: si dos admins guardan a la vez, el segundo recibe un conflicto.</summary>
    public byte[] Version { get; private set; } = [];

    public IReadOnlyCollection<FreeChannelPolicyChange> Changes => _changes.AsReadOnly();

    public FreeChannelLimits Limits =>
        new(
            Mode,
            FrequencyCap.Create(PushPerDay, PushPerSevenDays).Value,
            FrequencyCap.Create(InAppPerDay, InAppPerSevenDays).Value,
            QuietHoursWindow.Create(PushQuietHoursStart, PushQuietHoursEnd).Value,
            MinimumRecurrence.FromHours(MinimumRecurrenceHours).Value,
            DeviceFreshness.FromDays(DeviceFreshnessDays).Value,
            InvalidTokenSignalEnabled,
            PushEnabled,
            InAppEnabled
        );

    /// <summary>
    /// Valores aprobados (2026-11-29): Push 1/3, In-App 2/7, 21:00–08:00, 24 h, 30 días, midiendo, sin señal; Push e
    /// In-App encendidos (2026-11-30).
    /// </summary>
    public static FreeChannelPolicy CreateDefault(DateTime nowUtc) =>
        new()
        {
            Id = GlobalId,
            Mode = FreeChannelsMode.Measure,
            PushPerDay = FrequencyCap.PushDefault.PerDay,
            PushPerSevenDays = FrequencyCap.PushDefault.PerSevenDays,
            InAppPerDay = FrequencyCap.InAppDefault.PerDay,
            InAppPerSevenDays = FrequencyCap.InAppDefault.PerSevenDays,
            PushQuietHoursStart = QuietHoursWindow.Default.Starts,
            PushQuietHoursEnd = QuietHoursWindow.Default.Ends,
            MinimumRecurrenceHours = (int)MinimumRecurrence.Default.Interval.TotalHours,
            DeviceFreshnessDays = DeviceFreshness.Default.Days,
            PushEnabled = true,
            InAppEnabled = true,
            UpdatedAtUtc = nowUtc,
            UpdatedBy = Guid.Empty,
        };

    /// <summary>Motivo y actor obligatorios en todo cambio; se puede comprobar antes de tocar la política.</summary>
    public static Result ValidateChange(string? reason, Guid actorUserId)
    {
        if (string.IsNullOrWhiteSpace(reason))
            return Result.Failure(FreeChannelPolicyErrors.ReasonRequired);
        if (reason.Trim().Length > MaxReasonLength)
            return Result.Failure(FreeChannelPolicyErrors.ReasonTooLong);
        return actorUserId == Guid.Empty ? Result.Failure(FreeChannelPolicyErrors.ActorRequired) : Result.Success();
    }

    public Result StartEnforcing(string reason, Guid actorUserId, DateTime nowUtc) =>
        ChangeMode(FreeChannelsMode.Enforce, reason, actorUserId, nowUtc);

    public Result BackToMeasuring(string reason, Guid actorUserId, DateTime nowUtc) =>
        ChangeMode(FreeChannelsMode.Measure, reason, actorUserId, nowUtc);

    public Result ChangePushFrequencyCap(FrequencyCap cap, string reason, Guid actorUserId, DateTime nowUtc)
    {
        var before = Limits.PushCap;
        return Apply(
            "PushFrequencyCap",
            before.ToString(),
            cap.ToString(),
            before == cap,
            reason,
            actorUserId,
            nowUtc,
            () => (PushPerDay, PushPerSevenDays) = (cap.PerDay, cap.PerSevenDays)
        );
    }

    public Result ChangeInAppFrequencyCap(FrequencyCap cap, string reason, Guid actorUserId, DateTime nowUtc)
    {
        var before = Limits.InAppCap;
        return Apply(
            "InAppFrequencyCap",
            before.ToString(),
            cap.ToString(),
            before == cap,
            reason,
            actorUserId,
            nowUtc,
            () => (InAppPerDay, InAppPerSevenDays) = (cap.PerDay, cap.PerSevenDays)
        );
    }

    public Result ChangePushQuietHours(QuietHoursWindow window, string reason, Guid actorUserId, DateTime nowUtc)
    {
        var before = Limits.PushQuietHours;
        return Apply(
            "PushQuietHours",
            before.ToString(),
            window.ToString(),
            before == window,
            reason,
            actorUserId,
            nowUtc,
            () => (PushQuietHoursStart, PushQuietHoursEnd) = (window.Starts, window.Ends)
        );
    }

    public Result ChangeMinimumRecurrence(
        MinimumRecurrence recurrence,
        string reason,
        Guid actorUserId,
        DateTime nowUtc
    )
    {
        var before = Limits.MinimumRecurrence;
        return Apply(
            "MinimumRecurrence",
            before.ToString(),
            recurrence.ToString(),
            before == recurrence,
            reason,
            actorUserId,
            nowUtc,
            () => MinimumRecurrenceHours = (int)recurrence.Interval.TotalHours
        );
    }

    public Result ChangeDeviceFreshness(DeviceFreshness freshness, string reason, Guid actorUserId, DateTime nowUtc)
    {
        var before = Limits.DeviceFreshness;
        return Apply(
            "DeviceFreshness",
            before.ToString(),
            freshness.ToString(),
            before == freshness,
            reason,
            actorUserId,
            nowUtc,
            () => DeviceFreshnessDays = freshness.Days
        );
    }

    public Result EnableInvalidTokenSignal(string reason, Guid actorUserId, DateTime nowUtc) =>
        ChangeInvalidTokenSignal(true, reason, actorUserId, nowUtc);

    public Result DisableInvalidTokenSignal(string reason, Guid actorUserId, DateTime nowUtc) =>
        ChangeInvalidTokenSignal(false, reason, actorUserId, nowUtc);

    public Result EnablePush(string reason, Guid actorUserId, DateTime nowUtc) =>
        ChangeSwitch("PushChannel", PushEnabled, true, reason, actorUserId, nowUtc, () => PushEnabled = true);

    public Result DisablePush(string reason, Guid actorUserId, DateTime nowUtc) =>
        ChangeSwitch("PushChannel", PushEnabled, false, reason, actorUserId, nowUtc, () => PushEnabled = false);

    public Result EnableInApp(string reason, Guid actorUserId, DateTime nowUtc) =>
        ChangeSwitch("InAppChannel", InAppEnabled, true, reason, actorUserId, nowUtc, () => InAppEnabled = true);

    public Result DisableInApp(string reason, Guid actorUserId, DateTime nowUtc) =>
        ChangeSwitch("InAppChannel", InAppEnabled, false, reason, actorUserId, nowUtc, () => InAppEnabled = false);

    private Result ChangeSwitch(
        string setting,
        bool current,
        bool enabled,
        string reason,
        Guid actorUserId,
        DateTime nowUtc,
        Action change
    ) =>
        Apply(
            setting,
            current ? "On" : "Off",
            enabled ? "On" : "Off",
            current == enabled,
            reason,
            actorUserId,
            nowUtc,
            change
        );

    private Result ChangeMode(FreeChannelsMode mode, string reason, Guid actorUserId, DateTime nowUtc) =>
        Apply("Mode", Mode.ToString(), mode.ToString(), Mode == mode, reason, actorUserId, nowUtc, () => Mode = mode);

    private Result ChangeInvalidTokenSignal(bool enabled, string reason, Guid actorUserId, DateTime nowUtc) =>
        Apply(
            "InvalidTokenSignal",
            InvalidTokenSignalEnabled ? "On" : "Off",
            enabled ? "On" : "Off",
            InvalidTokenSignalEnabled == enabled,
            reason,
            actorUserId,
            nowUtc,
            () => InvalidTokenSignalEnabled = enabled
        );

    // Un solo camino para todo cambio: valida, aplica, deja historial y evento.
    private Result Apply(
        string setting,
        string before,
        string after,
        bool unchanged,
        string reason,
        Guid actorUserId,
        DateTime nowUtc,
        Action change
    )
    {
        var valid = ValidateChange(reason, actorUserId);
        if (valid.IsFailure)
            return valid;
        if (unchanged)
            return Result.Failure(FreeChannelPolicyErrors.NoChange);

        change();
        UpdatedAtUtc = nowUtc;
        UpdatedBy = actorUserId;
        var trimmed = reason.Trim();
        _changes.Add(FreeChannelPolicyChange.Record(Id, setting, before, after, trimmed, actorUserId, nowUtc));
        AddDomainEvent(new FreeChannelPolicyChangedDomainEvent(setting, before, after, actorUserId, nowUtc));
        return Result.Success();
    }
}
