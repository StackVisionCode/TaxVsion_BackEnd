using BuildingBlocks.Domain;
using BuildingBlocks.Results;

namespace TaxVision.Signature.Domain.Quota;

/// <summary>
/// Interruptor de la cuota de solicitudes de firma para toda la plataforma (una sola fila, sin oficina). Es de
/// Signature porque Signature aplica la cuota. Lo cambia PlatformAdmin sin redesplegar: un método con nombre por
/// modo, siempre con motivo, que deja historial y un evento.
/// </summary>
public sealed class SignatureQuotaPolicy : TenantlessAggregateRoot
{
    public const int MaxReasonLength = 500;

    /// <summary>Id de la única fila.</summary>
    public static readonly Guid GlobalId = new("5a9e0c71-3b2d-4e8f-9c16-00000000519a");

    private readonly List<SignatureQuotaPolicyChange> _changes = [];

    private SignatureQuotaPolicy() { }

    public SignatureQuotaMode Mode { get; private set; }
    public DateTime UpdatedAtUtc { get; private set; }

    [UserReference(UserReferenceKind.Provenance)]
    public Guid UpdatedBy { get; private set; }

    /// <summary>Concurrencia optimista: si dos admins guardan a la vez, el segundo recibe un conflicto.</summary>
    public byte[] Version { get; private set; } = [];

    public IReadOnlyCollection<SignatureQuotaPolicyChange> Changes => _changes.AsReadOnly();

    /// <summary>Desde cuándo rige el valor por defecto (dueño, 2026-12-01): ordena el anuncio sin fila guardada.</summary>
    public static readonly DateTime DefaultModeSinceUtc = new(2026, 12, 1, 0, 0, 0, DateTimeKind.Utc);

    /// <summary>Valor inicial aprobado (dueño, 2026-12-01): se hace cumplir.</summary>
    public static SignatureQuotaPolicy CreateDefault(DateTime nowUtc) =>
        new()
        {
            Id = GlobalId,
            Mode = SignatureQuotaMode.Enforce,
            UpdatedAtUtc = nowUtc,
            UpdatedBy = Guid.Empty,
        };

    /// <summary>Motivo y actor obligatorios en todo cambio; se puede comprobar antes de tocar la política.</summary>
    public static Result ValidateChange(string? reason, Guid actorUserId)
    {
        if (string.IsNullOrWhiteSpace(reason))
            return Result.Failure(SignatureQuotaPolicyErrors.ReasonRequired);
        if (reason.Trim().Length > MaxReasonLength)
            return Result.Failure(SignatureQuotaPolicyErrors.ReasonTooLong);
        return actorUserId == Guid.Empty ? Result.Failure(SignatureQuotaPolicyErrors.ActorRequired) : Result.Success();
    }

    public Result StartEnforcing(string reason, Guid actorUserId, DateTime nowUtc) =>
        ChangeMode(SignatureQuotaMode.Enforce, reason, actorUserId, nowUtc);

    public Result BackToMeasuring(string reason, Guid actorUserId, DateTime nowUtc) =>
        ChangeMode(SignatureQuotaMode.Measure, reason, actorUserId, nowUtc);

    public Result TurnOff(string reason, Guid actorUserId, DateTime nowUtc) =>
        ChangeMode(SignatureQuotaMode.Off, reason, actorUserId, nowUtc);

    // Un solo camino para todo cambio: valida, aplica, deja historial y evento.
    private Result ChangeMode(SignatureQuotaMode mode, string reason, Guid actorUserId, DateTime nowUtc)
    {
        var valid = ValidateChange(reason, actorUserId);
        if (valid.IsFailure)
            return valid;
        if (Mode == mode)
            return Result.Failure(SignatureQuotaPolicyErrors.NoChange);

        var before = Mode.ToString();
        Mode = mode;
        UpdatedAtUtc = nowUtc;
        UpdatedBy = actorUserId;
        _changes.Add(
            SignatureQuotaPolicyChange.Record(Id, "Mode", before, mode.ToString(), reason.Trim(), actorUserId, nowUtc)
        );
        AddDomainEvent(
            new SignatureQuotaPolicyChangedDomainEvent("Mode", before, mode.ToString(), actorUserId, nowUtc)
        );
        return Result.Success();
    }
}
