using TaxVision.Wallet.Domain.Pricing;

namespace TaxVision.Wallet.Tests.Domain;

public sealed class PricingErrorsTests
{
    [Fact]
    public void NoActiveVersion_keeps_the_code_and_has_an_english_message()
    {
        Assert.Equal("Pricing.NoActiveVersion", PricingErrors.NoActiveVersion.Code);
        Assert.Equal("There is no active price catalog.", PricingErrors.NoActiveVersion.Message);
    }

    [Fact]
    public void ChannelNotPriced_has_an_english_message_and_the_channel_in_params()
    {
        var error = PricingErrors.ChannelNotPriced("WhatsApp");

        Assert.Equal("Pricing.ChannelNotPriced", error.Code);
        Assert.Equal("The channel 'WhatsApp' has no rate in the active price catalog.", error.Message);
        Assert.Equal("WhatsApp", error.Params?["channel"]);
    }
}
