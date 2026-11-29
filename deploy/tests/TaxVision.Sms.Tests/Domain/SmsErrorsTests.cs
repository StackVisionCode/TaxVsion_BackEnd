using TaxVision.Sms.Domain;

namespace TaxVision.Sms.Tests.Domain;

public sealed class SmsErrorsTests
{
    [Fact]
    public void InsufficientFunds_does_not_format_money_and_sends_the_deficit_in_params()
    {
        var error = SmsErrors.InsufficientFunds(250_000, "USD");

        Assert.Equal("sms.insufficientFunds", error.Code);
        Assert.Equal("Insufficient wallet balance to send.", error.Message);
        Assert.Equal(250_000L, error.Params?["deficitMicros"]);
        Assert.Equal("USD", error.Params?["currency"]);
    }

    [Fact]
    public void WalletUnavailable_keeps_the_code_and_has_an_english_message()
    {
        Assert.Equal("sms.walletUnavailable", SmsErrors.WalletUnavailable.Code);
        Assert.Equal(
            "The wallet charge could not be authorized; try again in a few seconds.",
            SmsErrors.WalletUnavailable.Message
        );
    }
}
