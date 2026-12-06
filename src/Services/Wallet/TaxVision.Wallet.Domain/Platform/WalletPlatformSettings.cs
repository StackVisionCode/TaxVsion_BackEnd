using BuildingBlocks.Domain;
using BuildingBlocks.Results;

namespace TaxVision.Wallet.Domain.Platform;

/// <summary>
/// Valores de Wallet que administra PlatformAdmin (fila única, sin tenant). Hoy: el tope por ajuste manual del
/// operador, en micros y en valor absoluto (vale para abonos y débitos).
/// </summary>
public sealed class WalletPlatformSettings : BaseEntity
{
    public static readonly Guid SingletonId = new("c4d1a7e2-9b3f-4e58-8a6d-5f2e1b7c9d03");

    /// <summary>500 USD: valor inicial que decidió el dueño.</summary>
    public const long DefaultMaxAdjustmentMicros = 500_000_000;

    public const long MinMaxAdjustmentMicros = 1_000_000;
    public const long MaxMaxAdjustmentMicros = 100_000_000_000;

    private WalletPlatformSettings() { }

    public long MaxAdjustmentMicros { get; private set; }

    [UserReference(UserReferenceKind.Provenance, Note = "Operador que cambió el tope; vacío = semilla.")]
    public Guid UpdatedByUserId { get; private set; }
    public DateTime UpdatedAtUtc { get; private set; }

    /// <summary>Semilla de la migración y respaldo si falta la fila.</summary>
    public static WalletPlatformSettings Defaults() =>
        new()
        {
            Id = SingletonId,
            MaxAdjustmentMicros = DefaultMaxAdjustmentMicros,
            UpdatedByUserId = Guid.Empty,
            UpdatedAtUtc = DateTime.UnixEpoch,
        };

    public Result Update(long maxAdjustmentMicros, Guid actorUserId, DateTime nowUtc)
    {
        if (maxAdjustmentMicros is < MinMaxAdjustmentMicros or > MaxMaxAdjustmentMicros)
            return Result.Failure(WalletPlatformSettingsErrors.OutOfRange);

        MaxAdjustmentMicros = maxAdjustmentMicros;
        UpdatedByUserId = actorUserId;
        UpdatedAtUtc = nowUtc;
        return Result.Success();
    }

    /// <summary>El ajuste (con signo) no supera el tope en valor absoluto.</summary>
    public Result EnsureWithinAdjustmentLimit(long deltaMicros) =>
        deltaMicros > MaxAdjustmentMicros || deltaMicros < -MaxAdjustmentMicros
            ? Result.Failure(WalletPlatformSettingsErrors.AdjustmentAboveLimit)
            : Result.Success();
}

public static class WalletPlatformSettingsErrors
{
    public static readonly Error OutOfRange = new(
        "WalletPlatformSettings.OutOfRange",
        "The adjustment cap must be between 1 and 100,000 USD."
    );

    public static readonly Error AdjustmentAboveLimit = new(
        "Wallet.AdjustmentAboveLimit",
        "The adjustment exceeds the platform cap per adjustment."
    );
}
