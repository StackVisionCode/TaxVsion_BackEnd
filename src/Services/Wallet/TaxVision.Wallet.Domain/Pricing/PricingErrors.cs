using BuildingBlocks.Results;

namespace TaxVision.Wallet.Domain.Pricing;

public static class PricingErrors
{
    public static readonly Error NoActiveVersion = new("Pricing.NoActiveVersion", "There is no active price catalog.");

    public static Error ChannelNotPriced(string channel) =>
        new Error(
            "Pricing.ChannelNotPriced",
            $"The channel '{channel}' has no rate in the active price catalog."
        ).WithParams(("channel", channel));
}
