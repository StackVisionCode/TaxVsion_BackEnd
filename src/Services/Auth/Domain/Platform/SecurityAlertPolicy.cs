using BuildingBlocks.Domain;
using BuildingBlocks.Results;

namespace TaxVision.Auth.Domain.Platform;

/// <summary>
/// SP-37: umbrales de las alertas de seguridad de la plataforma. Una sola fila (<see cref="GlobalId"/>); la cambia un
/// operador desde la consola con motivo. Sin fila rigen los valores por defecto.
/// </summary>
public sealed class SecurityAlertPolicy
{
    public const string GlobalId = "global";

    public const int MinThreshold = 3;
    public const int MaxThreshold = 10_000;
    public const int MinWindowMinutes = 1;
    public const int MaxFailedLoginWindowMinutes = 1_440;

    /// <summary>Los accesos denegados se cuentan en cubos de un minuto en Redis que viven dos horas.</summary>
    public const int MaxAccessDeniedWindowMinutes = 60;

    private SecurityAlertPolicy() { }

    public string Id { get; private set; } = GlobalId;
    public int FailedLoginsPerAccount { get; private set; }
    public int FailedLoginsPerIp { get; private set; }
    public int FailedLoginWindowMinutes { get; private set; }
    public int AccessDeniedPerUser { get; private set; }
    public int AccessDeniedWindowMinutes { get; private set; }
    public bool AlertOnPrivilegedChanges { get; private set; }
    public bool AlertOnSupportActions { get; private set; }
    public DateTime UpdatedAtUtc { get; private set; }

    [UserReference(UserReferenceKind.Provenance)]
    public Guid UpdatedBy { get; private set; }

    /// <summary>Concurrencia optimista: si dos operadores guardan a la vez, el segundo recibe un conflicto.</summary>
    public byte[] Version { get; private set; } = [];

    public TimeSpan FailedLoginWindow => TimeSpan.FromMinutes(FailedLoginWindowMinutes);
    public TimeSpan AccessDeniedWindow => TimeSpan.FromMinutes(AccessDeniedWindowMinutes);

    public static SecurityAlertPolicy CreateDefault(DateTime nowUtc) =>
        new()
        {
            FailedLoginsPerAccount = 10,
            FailedLoginsPerIp = 30,
            FailedLoginWindowMinutes = 15,
            AccessDeniedPerUser = 30,
            AccessDeniedWindowMinutes = 10,
            AlertOnPrivilegedChanges = true,
            AlertOnSupportActions = true,
            UpdatedAtUtc = nowUtc,
            UpdatedBy = Guid.Empty,
        };

    public Result Change(SecurityAlertThresholds thresholds, string? reason, Guid actorUserId, DateTime nowUtc)
    {
        if (
            OutOfRange(thresholds.FailedLoginsPerAccount)
            || OutOfRange(thresholds.FailedLoginsPerIp)
            || OutOfRange(thresholds.AccessDeniedPerUser)
        )
            return Result.Failure(SecurityAlertPolicyErrors.ThresholdOutOfRange);

        if (
            thresholds.FailedLoginWindowMinutes is < MinWindowMinutes or > MaxFailedLoginWindowMinutes
            || thresholds.AccessDeniedWindowMinutes is < MinWindowMinutes or > MaxAccessDeniedWindowMinutes
        )
            return Result.Failure(SecurityAlertPolicyErrors.WindowOutOfRange);

        if (string.IsNullOrWhiteSpace(reason))
            return Result.Failure(SecurityAlertPolicyErrors.ReasonRequired);

        FailedLoginsPerAccount = thresholds.FailedLoginsPerAccount;
        FailedLoginsPerIp = thresholds.FailedLoginsPerIp;
        FailedLoginWindowMinutes = thresholds.FailedLoginWindowMinutes;
        AccessDeniedPerUser = thresholds.AccessDeniedPerUser;
        AccessDeniedWindowMinutes = thresholds.AccessDeniedWindowMinutes;
        AlertOnPrivilegedChanges = thresholds.AlertOnPrivilegedChanges;
        AlertOnSupportActions = thresholds.AlertOnSupportActions;
        UpdatedAtUtc = nowUtc;
        UpdatedBy = actorUserId;
        return Result.Success();
    }

    public SecurityAlertThresholds Thresholds =>
        new(
            FailedLoginsPerAccount,
            FailedLoginsPerIp,
            FailedLoginWindowMinutes,
            AccessDeniedPerUser,
            AccessDeniedWindowMinutes,
            AlertOnPrivilegedChanges,
            AlertOnSupportActions
        );

    private static bool OutOfRange(int threshold) => threshold is < MinThreshold or > MaxThreshold;
}

/// <summary>Los valores que el operador edita en la consola.</summary>
public sealed record SecurityAlertThresholds(
    int FailedLoginsPerAccount,
    int FailedLoginsPerIp,
    int FailedLoginWindowMinutes,
    int AccessDeniedPerUser,
    int AccessDeniedWindowMinutes,
    bool AlertOnPrivilegedChanges,
    bool AlertOnSupportActions
);

public static class SecurityAlertPolicyErrors
{
    public static readonly Error ThresholdOutOfRange = new(
        "SecurityAlertPolicy.ThresholdOutOfRange",
        $"Each threshold must be between {SecurityAlertPolicy.MinThreshold} and {SecurityAlertPolicy.MaxThreshold}."
    );

    public static readonly Error WindowOutOfRange = new(
        "SecurityAlertPolicy.WindowOutOfRange",
        $"Failed sign-ins are counted over {SecurityAlertPolicy.MinWindowMinutes}-{SecurityAlertPolicy.MaxFailedLoginWindowMinutes} "
            + $"minutes and denied access over {SecurityAlertPolicy.MinWindowMinutes}-{SecurityAlertPolicy.MaxAccessDeniedWindowMinutes} minutes."
    );

    public static readonly Error ReasonRequired = new("SecurityAlertPolicy.ReasonRequired", "A reason is required.");
}
