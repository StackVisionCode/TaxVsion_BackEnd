using BuildingBlocks.Domain;
using BuildingBlocks.Results;

namespace TaxVision.Connectors.Domain.Accounts;

/// <summary>
/// Interruptor del tope de buzones conectados para toda la plataforma (una sola fila, sin oficina). Es de
/// Connectors porque Connectors aplical tope. Lo cambia PlatformAdmin sin redesplegar: un método con nombre por
/// modo, siempre con motivo, que deja historial y un evento.
/// </summary>
public sealed class MailboxQuotaPolicy : TenantlessAggregateRoot
{
    public const int MaxReasonLength = 500;

    /// <summary>Id de la única fila.</summary>
    public static readonly Guid GlobalId = new("c3b1e7d2-8a4f-4f61-b2e9-0000000a11b0");

    private readonly List<MailboxQuotaPolicyChange> _changes = [];

    private MailboxQuotaPolicy() { }

    /// <summary>SCR-PC: tope por defecto de correos automáticos al día por buzón, por debajo del límite de Gmail y Microsoft.</summary>
    public const int DefaultAutomatedDailyCap = 500;
    public const int MaxAutomatedDailyCap = 10000;

    public MailboxCapacityMode Mode { get; private set; }

    /// <summary>Correos automáticos al día por buzón; al pasarlo, salen por el sistema en nombre de la oficina.</summary>
    public int AutomatedDailyCap { get; private set; } = DefaultAutomatedDailyCap;
    public DateTime UpdatedAtUtc { get; private set; }

    [UserReference(UserReferenceKind.Provenance)]
    public Guid UpdatedBy { get; private set; }

    /// <summary>Concurrencia optimista: si dos admins guardan a la vez, el segundo recibe un conflicto.</summary>
    public byte[] Version { get; private set; } = [];

    public IReadOnlyCollection<MailboxQuotaPolicyChange> Changes => _changes.AsReadOnly();

    /// <summary>Desde cuándo rige el valor por defecto (dueño, 2026-12-01): ordena el anuncio sin fila guardada.</summary>
    public static readonly DateTime DefaultModeSinceUtc = new(2026, 12, 1, 0, 0, 0, DateTimeKind.Utc);

    /// <summary>Valor inicial aprobado (dueño, 2026-12-01): no deja conectar por encima del tope; nunca desconecta.</summary>
    public static MailboxQuotaPolicy CreateDefault(DateTime nowUtc) =>
        new()
        {
            Id = GlobalId,
            Mode = MailboxCapacityMode.Enforce,
            AutomatedDailyCap = DefaultAutomatedDailyCap,
            UpdatedAtUtc = nowUtc,
            UpdatedBy = Guid.Empty,
        };

    /// <summary>Motivo y actor obligatorios en todo cambio; se puede comprobar antes de tocar la política.</summary>
    public static Result ValidateChange(string? reason, Guid actorUserId)
    {
        if (string.IsNullOrWhiteSpace(reason))
            return Result.Failure(MailboxQuotaPolicyErrors.ReasonRequired);
        if (reason.Trim().Length > MaxReasonLength)
            return Result.Failure(MailboxQuotaPolicyErrors.ReasonTooLong);
        return actorUserId == Guid.Empty ? Result.Failure(MailboxQuotaPolicyErrors.ActorRequired) : Result.Success();
    }

    public Result StartEnforcing(string reason, Guid actorUserId, DateTime nowUtc) =>
        ChangeMode(MailboxCapacityMode.Enforce, reason, actorUserId, nowUtc);

    public Result BackToMeasuring(string reason, Guid actorUserId, DateTime nowUtc) =>
        ChangeMode(MailboxCapacityMode.Measure, reason, actorUserId, nowUtc);

    public Result TurnOff(string reason, Guid actorUserId, DateTime nowUtc) =>
        ChangeMode(MailboxCapacityMode.Off, reason, actorUserId, nowUtc);

    /// <summary>Cambia el tope diario de automáticos por buzón (1 a 10000), con motivo e historial.</summary>
    public Result ChangeAutomatedDailyCap(int cap, string reason, Guid actorUserId, DateTime nowUtc)
    {
        var valid = ValidateChange(reason, actorUserId);
        if (valid.IsFailure)
            return valid;
        if (cap is < 1 or > MaxAutomatedDailyCap)
            return Result.Failure(MailboxQuotaPolicyErrors.InvalidAutomatedDailyCap);
        if (cap == AutomatedDailyCap)
            return Result.Failure(MailboxQuotaPolicyErrors.NoChange);

        var before = AutomatedDailyCap.ToString(System.Globalization.CultureInfo.InvariantCulture);
        var after = cap.ToString(System.Globalization.CultureInfo.InvariantCulture);
        AutomatedDailyCap = cap;
        UpdatedAtUtc = nowUtc;
        UpdatedBy = actorUserId;
        _changes.Add(
            MailboxQuotaPolicyChange.Record(Id, "AutomatedDailyCap", before, after, reason.Trim(), actorUserId, nowUtc)
        );
        AddDomainEvent(
            new MailboxQuotaPolicyChangedDomainEvent("AutomatedDailyCap", before, after, actorUserId, nowUtc)
        );
        return Result.Success();
    }

    // Un solo camino para todo cambio: valida, aplica, deja historial y evento.
    private Result ChangeMode(MailboxCapacityMode mode, string reason, Guid actorUserId, DateTime nowUtc)
    {
        var valid = ValidateChange(reason, actorUserId);
        if (valid.IsFailure)
            return valid;
        if (Mode == mode)
            return Result.Failure(MailboxQuotaPolicyErrors.NoChange);

        var before = Mode.ToString();
        Mode = mode;
        UpdatedAtUtc = nowUtc;
        UpdatedBy = actorUserId;
        _changes.Add(
            MailboxQuotaPolicyChange.Record(Id, "Mode", before, mode.ToString(), reason.Trim(), actorUserId, nowUtc)
        );
        AddDomainEvent(new MailboxQuotaPolicyChangedDomainEvent("Mode", before, mode.ToString(), actorUserId, nowUtc));
        return Result.Success();
    }
}
