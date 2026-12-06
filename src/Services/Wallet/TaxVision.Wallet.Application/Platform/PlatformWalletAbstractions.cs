using BuildingBlocks.Results;
using TaxVision.Wallet.Domain.Platform;

namespace TaxVision.Wallet.Application.Platform;

/// <summary>Fila única de ajustes de plataforma de Wallet (sembrada por la migración).</summary>
public interface IWalletPlatformSettingsRepository
{
    /// <summary>Sin seguimiento, para leer el tope.</summary>
    Task<WalletPlatformSettings?> GetAsync(CancellationToken ct = default);

    Task<WalletPlatformSettings?> GetForUpdateAsync(CancellationToken ct = default);

    Task AddAsync(WalletPlatformSettings settings, CancellationToken ct = default);
}

/// <summary>Lecturas de plataforma que cruzan todas las oficinas.</summary>
public interface IPlatformWalletReader
{
    /// <summary>Gasto y movimientos de dinero del rango [desde, hasta), con las oficinas que más gastaron.</summary>
    Task<PlatformWalletSpendView> GetSpendAsync(
        DateTime fromUtc,
        DateTime toUtcExclusive,
        int top,
        CancellationToken ct = default
    );
}

/// <summary>Ajuste manual del operador como asiento del ledger.</summary>
public static class PlatformWalletAdjustments
{
    public const string ReferenceType = "platform-adjustment";
    public const int MaxKeyLength = 100;

    /// <summary>La clave de idempotencia del operador pasa a ser la clave de operación del asiento.</summary>
    public static string OperationKey(string idempotencyKey) => $"{ReferenceType}:{idempotencyKey}";
}

public static class PlatformWalletErrors
{
    public static readonly Error IdempotencyKeyRequired = new(
        "Wallet.IdempotencyKeyRequired",
        "An Idempotency-Key of up to 100 characters is required."
    );

    public static readonly Error AmountRequired = new(
        "Wallet.AdjustmentAmountRequired",
        "The adjustment amount must not be zero."
    );

    public static readonly Error AdjustmentConflict = new(
        "Wallet.AdjustmentConflict",
        "This Idempotency-Key was already used for a different adjustment."
    );
}
