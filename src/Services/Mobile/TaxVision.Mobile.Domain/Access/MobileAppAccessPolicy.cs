using BuildingBlocks.Domain;
using BuildingBlocks.Results;

namespace TaxVision.Mobile.Domain.Access;

/// <summary>
/// Interruptor del acceso a la app del cliente para toda la plataforma (una sola fila, sin oficina). Lo leen la puerta
/// de viajes y el filtro <c>[AllowApplications]</c>. Lo cambia PlatformAdmin sin redesplegar: un método con nombre por
/// modo, siempre con motivo, que deja historial y un evento.
/// </summary>
public sealed class MobileAppAccessPolicy : TenantlessAggregateRoot
{
    public const int MaxReasonLength = 500;

    /// <summary>Id de la única fila.</summary>
    public static readonly Guid GlobalId = new("7c1d4e92-6a3b-4f05-8d27-00000000a9b1");

    private readonly List<MobileAppAccessPolicyChange> _changes = [];

    private MobileAppAccessPolicy() { }

    public MobileAppAccessMode Mode { get; private set; }
    public DateTime UpdatedAtUtc { get; private set; }

    [UserReference(UserReferenceKind.Provenance)]
    public Guid UpdatedBy { get; private set; }

    /// <summary>Concurrencia optimista: si dos admins guardan a la vez, el segundo recibe un conflicto.</summary>
    public byte[] Version { get; private set; } = [];

    public IReadOnlyCollection<MobileAppAccessPolicyChange> Changes => _changes.AsReadOnly();

    /// <summary>Valor inicial aprobado (APP-PB, 2026-11-30): Enforce; nadie pierde nada mientras la foto no lo quite.</summary>
    public static MobileAppAccessPolicy CreateDefault(DateTime nowUtc) =>
        new()
        {
            Id = GlobalId,
            Mode = MobileAppAccessMode.Enforce,
            UpdatedAtUtc = nowUtc,
            UpdatedBy = Guid.Empty,
        };

    /// <summary>Motivo y actor obligatorios en todo cambio; se puede comprobar antes de tocar la política.</summary>
    public static Result ValidateChange(string? reason, Guid actorUserId)
    {
        if (string.IsNullOrWhiteSpace(reason))
            return Result.Failure(MobileAppAccessPolicyErrors.ReasonRequired);
        if (reason.Trim().Length > MaxReasonLength)
            return Result.Failure(MobileAppAccessPolicyErrors.ReasonTooLong);
        return actorUserId == Guid.Empty ? Result.Failure(MobileAppAccessPolicyErrors.ActorRequired) : Result.Success();
    }

    public Result StartEnforcing(string reason, Guid actorUserId, DateTime nowUtc) =>
        ChangeMode(MobileAppAccessMode.Enforce, reason, actorUserId, nowUtc);

    public Result StartMeasuring(string reason, Guid actorUserId, DateTime nowUtc) =>
        ChangeMode(MobileAppAccessMode.Measure, reason, actorUserId, nowUtc);

    public Result TurnOff(string reason, Guid actorUserId, DateTime nowUtc) =>
        ChangeMode(MobileAppAccessMode.Off, reason, actorUserId, nowUtc);

    // Un solo camino para todo cambio: valida, aplica, deja historial y evento.
    private Result ChangeMode(MobileAppAccessMode mode, string reason, Guid actorUserId, DateTime nowUtc)
    {
        var valid = ValidateChange(reason, actorUserId);
        if (valid.IsFailure)
            return valid;
        if (Mode == mode)
            return Result.Failure(MobileAppAccessPolicyErrors.NoChange);

        var before = Mode.ToString();
        Mode = mode;
        UpdatedAtUtc = nowUtc;
        UpdatedBy = actorUserId;
        _changes.Add(
            MobileAppAccessPolicyChange.Record(Id, "Mode", before, mode.ToString(), reason.Trim(), actorUserId, nowUtc)
        );
        AddDomainEvent(
            new MobileAppAccessPolicyChangedDomainEvent("Mode", before, mode.ToString(), actorUserId, nowUtc)
        );
        return Result.Success();
    }
}
