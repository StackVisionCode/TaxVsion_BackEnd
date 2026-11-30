using TaxVision.Campaigns.Domain.Runs;

namespace TaxVision.Campaigns.Tests.Domain;

public sealed class CampaignRunErrorsTests
{
    [Fact]
    public void InsufficientFunds_does_not_format_money_and_sends_the_deficit_in_params()
    {
        var error = CampaignRunErrors.InsufficientFunds(1_500_000, "USD");

        Assert.Equal("CampaignRun.InsufficientFunds", error.Code);
        Assert.Equal("Insufficient wallet balance to send.", error.Message);
        Assert.Equal(1_500_000L, error.Params?["deficitMicros"]);
        Assert.Equal("USD", error.Params?["currency"]);
    }

    [Fact]
    public void WalletUnavailable_keeps_the_code_and_has_an_english_message()
    {
        Assert.Equal("CampaignRun.WalletUnavailable", CampaignRunErrors.WalletUnavailable.Code);
        Assert.Equal(
            "The wallet charge could not be authorized; try again in a few seconds.",
            CampaignRunErrors.WalletUnavailable.Message
        );
    }

    [Fact]
    public void NoRecipients_explains_that_nobody_can_receive_the_channels()
    {
        Assert.Equal("CampaignRun.NoRecipients", CampaignRunErrors.NoRecipients.Code);
        Assert.Equal(
            "No one in this audience can receive the selected channels.",
            CampaignRunErrors.NoRecipients.Message
        );
    }
}
