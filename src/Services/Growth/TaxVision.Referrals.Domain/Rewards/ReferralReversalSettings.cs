using BuildingBlocks.Domain;
using BuildingBlocks.Results;

namespace TaxVision.Referrals.Domain.Rewards;

/// <summary>
/// Reglas de reversa de premios (fila única de la plataforma, sin oficina; D-90): ventana desde el crédito y tope de
/// intentos al Wallet antes de pasar a revisión manual. Se editan en la consola.
/// </summary>
public sealed class ReferralReversalSettings : BaseEntity
{
    public static readonly Guid SingletonId = new("6b2f3c1e-5d0a-4a8e-9f3b-2c7d1e8a4b60");

    /// <summary>60 días desde el premio: decisión del dueño (D-90).</summary>
    public const int DefaultReversalWindowDays = 60;

    /// <summary>3 intentos y luego revisión manual (D-90).</summary>
    public const int DefaultMaxReversalAttempts = 3;

    public const int MaxReversalWindowDays = 365;
    public const int MaxReversalAttemptsLimit = 10;

    private ReferralReversalSettings() { }

    public int ReversalWindowDays { get; private set; }
    public int MaxReversalAttempts { get; private set; }

    [UserReference(UserReferenceKind.Provenance, Note = "Operador que cambió las reglas; vacío = semilla.")]
    public Guid UpdatedByUserId { get; private set; }
    public DateTime UpdatedAtUtc { get; private set; }

    /// <summary>Semilla de la migración y respaldo si falta la fila.</summary>
    public static ReferralReversalSettings Defaults() =>
        new()
        {
            Id = SingletonId,
            ReversalWindowDays = DefaultReversalWindowDays,
            MaxReversalAttempts = DefaultMaxReversalAttempts,
            UpdatedByUserId = Guid.Empty,
            UpdatedAtUtc = DateTime.UnixEpoch,
        };

    public Result Update(int reversalWindowDays, int maxReversalAttempts, Guid actorUserId, DateTime nowUtc)
    {
        if (actorUserId == Guid.Empty)
            return Result.Failure(ReferralReversalSettingsErrors.InvalidActor);

        if (
            reversalWindowDays is < 1 or > MaxReversalWindowDays
            || maxReversalAttempts is < 1 or > MaxReversalAttemptsLimit
        )
            return Result.Failure(ReferralReversalSettingsErrors.OutOfRange);

        ReversalWindowDays = reversalWindowDays;
        MaxReversalAttempts = maxReversalAttempts;
        UpdatedByUserId = actorUserId;
        UpdatedAtUtc = nowUtc;
        return Result.Success();
    }
}

public static class ReferralReversalSettingsErrors
{
    public static readonly Error OutOfRange = new(
        "ReferralReward.ReversalSettings.OutOfRange",
        "The reversal window must be between 1 and 365 days, and the attempts between 1 and 10."
    );

    public static readonly Error InvalidActor = new(
        "ReferralReward.ReversalSettings.InvalidActor",
        "ActorUserId is required."
    );
}
