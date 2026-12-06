using BuildingBlocks.Results;
using TaxVision.Wallet.Domain.Wallet;

namespace TaxVision.Wallet.Tests.Domain;

// El mensaje es la fuente inglesa del catálogo de errores del front; los códigos no cambian.
public sealed class WalletErrorsTests
{
    public static TheoryData<Error, string, string> Errors =>
        new()
        {
            { WalletErrors.NotFound, "Wallet.NotFound", "Wallet not found." },
            { WalletErrors.CurrencyRequired, "Wallet.CurrencyRequired", "The currency is required." },
            {
                WalletErrors.OperationKeyRequired,
                "Wallet.OperationKeyRequired",
                "The operation key (opKey) is required."
            },
            { WalletErrors.AmountNotPositive, "Wallet.AmountNotPositive", "The amount must be greater than zero." },
            {
                WalletErrors.InsufficientFunds,
                "Wallet.InsufficientFunds",
                "Insufficient balance to complete the operation."
            },
            {
                WalletErrors.InsufficientHold,
                "Wallet.InsufficientHold",
                "There is not enough held balance (Held) for this operation."
            },
            { WalletErrors.Frozen, "Wallet.Frozen", "The wallet is frozen: it does not accept new holds." },
            { WalletErrors.AlreadyFrozen, "Wallet.AlreadyFrozen", "The wallet is already frozen." },
            { WalletErrors.NotFrozen, "Wallet.NotFrozen", "The wallet is not frozen." },
            {
                WalletErrors.CurrencyMismatch,
                "Wallet.CurrencyMismatch",
                "The operation currency does not match the wallet currency."
            },
        };

    [Theory]
    [MemberData(nameof(Errors))]
    public void Keeps_the_code_and_has_an_english_message(Error error, string code, string message)
    {
        Assert.Equal(code, error.Code);
        Assert.Equal(message, error.Message);
    }
}
