using BuildingBlocks.Domain;
using BuildingBlocks.Results;

namespace TaxVision.Auth.Domain.ApplicationAccess;

/// <summary>
/// Interruptor del acceso comercial por aplicación para toda la plataforma (una sola fila, sin oficina). Es de Auth
/// porque Auth lo hace cumplir al emitir y renovar sesiones. Lo cambia PlatformAdmin sin redesplegar: un método con
/// nombre por modo, siempre con motivo, que deja historial y un evento (APP-PB).
/// </summary>
public sealed class PlatformApplicationAccessPolicy : TenantlessAggregateRoot
{
    public const int MaxReasonLength = 500;

    /// <summary>Id de la única fila.</summary>
    public static readonly Guid GlobalId = new("6b1f2d83-4c5e-4a70-9d21-0000000a99c5");

    private readonly List<PlatformApplicationAccessPolicyChange> _changes = [];

    private PlatformApplicationAccessPolicy() { }

    public ApplicationAccessMode Mode { get; private set; }

    /// <summary>Inv. 08 F4 (D2): interruptor del cupo de clientes con acceso. Por defecto, Enforce.</summary>
    public ApplicationAccessMode PortalAccountLimitMode { get; private set; } = ApplicationAccessMode.Enforce;
    public DateTime UpdatedAtUtc { get; private set; }

    [UserReference(UserReferenceKind.Provenance)]
    public Guid UpdatedBy { get; private set; }

    /// <summary>Concurrencia optimista: si dos admins guardan a la vez, el segundo recibe un conflicto.</summary>
    public byte[] Version { get; private set; } = [];

    public IReadOnlyCollection<PlatformApplicationAccessPolicyChange> Changes => _changes.AsReadOnly();

    /// <summary>Valor inicial aprobado (APP-PB, 2026-11-30): hace cumplir; nadie pierde nada hasta vender.</summary>
    public static PlatformApplicationAccessPolicy CreateDefault(DateTime nowUtc) =>
        new()
        {
            Id = GlobalId,
            Mode = ApplicationAccessMode.Enforce,
            PortalAccountLimitMode = ApplicationAccessMode.Enforce,
            UpdatedAtUtc = nowUtc,
            UpdatedBy = Guid.Empty,
        };

    /// <summary>Motivo y actor obligatorios en todo cambio; se puede comprobar antes de tocar la política.</summary>
    public static Result ValidateChange(string? reason, Guid actorUserId)
    {
        if (string.IsNullOrWhiteSpace(reason))
            return Result.Failure(PlatformApplicationAccessPolicyErrors.ReasonRequired);
        if (reason.Trim().Length > MaxReasonLength)
            return Result.Failure(PlatformApplicationAccessPolicyErrors.ReasonTooLong);
        return actorUserId == Guid.Empty
            ? Result.Failure(PlatformApplicationAccessPolicyErrors.ActorRequired)
            : Result.Success();
    }

    public Result StartEnforcing(string reason, Guid actorUserId, DateTime nowUtc) =>
        ChangeMode(ApplicationAccessMode.Enforce, reason, actorUserId, nowUtc);

    public Result StartMeasuring(string reason, Guid actorUserId, DateTime nowUtc) =>
        ChangeMode(ApplicationAccessMode.Measure, reason, actorUserId, nowUtc);

    public Result TurnOff(string reason, Guid actorUserId, DateTime nowUtc) =>
        ChangeMode(ApplicationAccessMode.Off, reason, actorUserId, nowUtc);

    /// <summary>Cambia el modo del cupo de clientes con acceso, con motivo; deja historial y evento.</summary>
    public Result ChangePortalAccountLimitMode(
        ApplicationAccessMode mode,
        string reason,
        Guid actorUserId,
        DateTime nowUtc
    )
    {
        var valid = ValidateChange(reason, actorUserId);
        if (valid.IsFailure)
            return valid;
        if (!Enum.IsDefined(mode))
            return Result.Failure(PlatformApplicationAccessPolicyErrors.InvalidMode);
        if (PortalAccountLimitMode == mode)
            return Result.Failure(PlatformApplicationAccessPolicyErrors.NoChange);

        var before = PortalAccountLimitMode.ToString();
        PortalAccountLimitMode = mode;
        Record(PortalAccountLimitSetting, before, mode.ToString(), reason, actorUserId, nowUtc);
        return Result.Success();
    }

    public const string PortalAccountLimitSetting = "PortalAccountLimitMode";

    private void Record(string setting, string before, string after, string reason, Guid actorUserId, DateTime nowUtc)
    {
        UpdatedAtUtc = nowUtc;
        UpdatedBy = actorUserId;
        _changes.Add(
            PlatformApplicationAccessPolicyChange.Record(Id, setting, before, after, reason.Trim(), actorUserId, nowUtc)
        );
        AddDomainEvent(
            new PlatformApplicationAccessPolicyChangedDomainEvent(setting, before, after, actorUserId, nowUtc)
        );
    }

    // Un solo camino para todo cambio: valida, aplica, deja historial y evento.
    private Result ChangeMode(ApplicationAccessMode mode, string reason, Guid actorUserId, DateTime nowUtc)
    {
        var valid = ValidateChange(reason, actorUserId);
        if (valid.IsFailure)
            return valid;
        if (Mode == mode)
            return Result.Failure(PlatformApplicationAccessPolicyErrors.NoChange);

        var before = Mode.ToString();
        Mode = mode;
        UpdatedAtUtc = nowUtc;
        UpdatedBy = actorUserId;
        _changes.Add(
            PlatformApplicationAccessPolicyChange.Record(
                Id,
                "Mode",
                before,
                mode.ToString(),
                reason.Trim(),
                actorUserId,
                nowUtc
            )
        );
        AddDomainEvent(
            new PlatformApplicationAccessPolicyChangedDomainEvent("Mode", before, mode.ToString(), actorUserId, nowUtc)
        );
        return Result.Success();
    }
}
