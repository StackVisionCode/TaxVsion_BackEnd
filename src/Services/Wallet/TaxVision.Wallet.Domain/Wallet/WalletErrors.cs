using BuildingBlocks.Results;

namespace TaxVision.Wallet.Domain.Wallet;

/// <summary>
/// Errores de dominio del monedero (mismo patrón que <c>NoteErrors</c> en el esqueleto Notes).
/// <see cref="NotFound"/> se usa en Application (post-fetch, guardrail 8), nunca dentro del aggregate.
/// </summary>
public static class WalletErrors
{
    public static readonly Error NotFound = new("Wallet.NotFound", "Wallet not found.");
    public static readonly Error TenantRequired = new("Wallet.TenantRequired", "TenantId is required.");
    public static readonly Error CurrencyRequired = new("Wallet.CurrencyRequired", "The currency is required.");
    public static readonly Error OperationKeyRequired = new(
        "Wallet.OperationKeyRequired",
        "The operation key (opKey) is required."
    );
    public static readonly Error AmountNotPositive = new(
        "Wallet.AmountNotPositive",
        "The amount must be greater than zero."
    );
    public static readonly Error InsufficientFunds = new(
        "Wallet.InsufficientFunds",
        "Insufficient balance to complete the operation."
    );
    public static readonly Error InsufficientRewardBalance = new(
        "Wallet.InsufficientRewardBalance",
        "There is not enough reward balance left to reverse."
    );
    public static readonly Error NegativeBalance = new(
        "Wallet.NegativeBalance",
        "The wallet owes money. Add funds or post an adjustment before unfreezing it."
    );
    public static readonly Error InsufficientHold = new(
        "Wallet.InsufficientHold",
        "There is not enough held balance (Held) for this operation."
    );
    public static readonly Error Frozen = new("Wallet.Frozen", "The wallet is frozen: it does not accept new holds.");
    public static readonly Error AlreadyFrozen = new("Wallet.AlreadyFrozen", "The wallet is already frozen.");
    public static readonly Error NotFrozen = new("Wallet.NotFrozen", "The wallet is not frozen.");
    public static readonly Error CurrencyMismatch = new(
        "Wallet.CurrencyMismatch",
        "The operation currency does not match the wallet currency."
    );
    public static readonly Error TopUpNotPending = new(
        "Wallet.TopUpNotPending",
        "This top-up order can no longer start a checkout."
    );
}
