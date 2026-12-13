using BuildingBlocks.Domain;
using BuildingBlocks.Results;

namespace TaxVision.Auth.Domain.Ownership;

/// <summary>
/// Plazos del soporte de identidad y de la transferencia de dueño, editables en la consola. Una sola fila
/// (<see cref="GlobalId"/>). Las esperas de soporte nunca bajan de las del procedimiento (24 h y 7 días).
/// </summary>
public sealed class IdentitySupportPolicy
{
    public const string GlobalId = "global";

    public const int MinMfaResetWaitHours = 24;
    public const int MaxMfaResetWaitHours = 168;
    public const int MinOwnerChangeWaitDays = 7;
    public const int MaxOwnerChangeWaitDays = 30;
    public const int MinTransferDays = 1;
    public const int MaxTransferDays = 30;

    private IdentitySupportPolicy() { }

    public string Id { get; private set; } = GlobalId;

    /// <summary>Espera antes de aplicar un reset de MFA por soporte.</summary>
    public int MfaResetWaitHours { get; private set; }

    /// <summary>Espera sin objeción antes de aplicar un cambio de dueño por soporte.</summary>
    public int OwnerChangeWaitDays { get; private set; }

    /// <summary>Días para aceptar una transferencia de dueño antes de que caduque.</summary>
    public int TransferAcceptDays { get; private set; }

    /// <summary>Días en que el dueño anterior puede revertir una transferencia aceptada.</summary>
    public int TransferRevertDays { get; private set; }

    public DateTime UpdatedAtUtc { get; private set; }

    [UserReference(UserReferenceKind.Provenance)]
    public Guid UpdatedBy { get; private set; }

    public byte[] Version { get; private set; } = [];

    public TimeSpan MfaResetWait => TimeSpan.FromHours(MfaResetWaitHours);
    public TimeSpan OwnerChangeWait => TimeSpan.FromDays(OwnerChangeWaitDays);
    public TimeSpan TransferAcceptWindow => TimeSpan.FromDays(TransferAcceptDays);
    public TimeSpan TransferRevertWindow => TimeSpan.FromDays(TransferRevertDays);

    public static IdentitySupportPolicy CreateDefault(DateTime nowUtc) =>
        new()
        {
            MfaResetWaitHours = 24,
            OwnerChangeWaitDays = 7,
            TransferAcceptDays = 7,
            TransferRevertDays = 7,
            UpdatedAtUtc = nowUtc,
            UpdatedBy = Guid.Empty,
        };

    public Result Change(
        int mfaResetWaitHours,
        int ownerChangeWaitDays,
        int transferAcceptDays,
        int transferRevertDays,
        string? reason,
        Guid actorUserId,
        DateTime nowUtc
    )
    {
        if (
            mfaResetWaitHours is < MinMfaResetWaitHours or > MaxMfaResetWaitHours
            || ownerChangeWaitDays is < MinOwnerChangeWaitDays or > MaxOwnerChangeWaitDays
            || transferAcceptDays is < MinTransferDays or > MaxTransferDays
            || transferRevertDays is < MinTransferDays or > MaxTransferDays
        )
            return Result.Failure(
                new Error(
                    "IdentitySupportPolicy.OutOfRange",
                    $"Two-step reset wait {MinMfaResetWaitHours}-{MaxMfaResetWaitHours} h, owner change wait "
                        + $"{MinOwnerChangeWaitDays}-{MaxOwnerChangeWaitDays} days, transfer windows "
                        + $"{MinTransferDays}-{MaxTransferDays} days."
                )
            );
        if (string.IsNullOrWhiteSpace(reason))
            return Result.Failure(new Error("IdentitySupportPolicy.ReasonRequired", "A reason is required."));

        MfaResetWaitHours = mfaResetWaitHours;
        OwnerChangeWaitDays = ownerChangeWaitDays;
        TransferAcceptDays = transferAcceptDays;
        TransferRevertDays = transferRevertDays;
        UpdatedAtUtc = nowUtc;
        UpdatedBy = actorUserId;
        return Result.Success();
    }
}
