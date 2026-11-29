using TaxVision.Subscription.Domain.Seats;
using TaxVision.Subscription.Domain.ValueObjects;

namespace TaxVision.Subscription.Tests.Domain;

// PRC-01: un precio nuevo de asiento abre una edición nueva de ese tipo; los demás tipos no cambian.
public sealed class SeatPriceEditionTests
{
    private static readonly DateTime Now = new(2026, 11, 29, 12, 0, 0, DateTimeKind.Utc);
    private static readonly Guid Admin = Guid.NewGuid();

    [Fact]
    public void A_new_seat_price_opens_a_new_edition_for_that_type_only()
    {
        var pricing = Catalog();

        var revised = pricing.ReviseTypePrices(SeatType.Standard, Usd(15m), Usd(150m), "Repricing", Admin, Now);

        Assert.True(revised.IsSuccess);
        Assert.True(revised.Value);
        var edition = Assert.Single(pricing.PriceEditions);
        Assert.Equal(SeatType.Standard, edition.SeatType);
        Assert.Equal(1, edition.Version);
        Assert.Equal("Repricing", edition.Reason);
        Assert.Equal(15m, edition.Monthly.Amount);
        Assert.Equal(150m, edition.Yearly.Amount);
        Assert.Equal(1, pricing.EditionVersionFor(SeatType.Standard));
        Assert.Equal(0, pricing.EditionVersionFor(SeatType.Portal));
        var contracted = pricing.ContractedPriceFor(SeatType.Standard);
        Assert.Equal(edition.Id, contracted.EditionId);
        Assert.Equal(15m, contracted.Monthly!.Amount);
        Assert.Equal(5m, pricing.ResolveUnitPrice(SeatType.Portal, BillingCycle.Monthly).Value.Amount);
    }

    [Fact]
    public void The_same_seat_price_opens_no_edition()
    {
        var pricing = Catalog();

        var revised = pricing.ReviseTypePrices(SeatType.Standard, Usd(12m), Usd(120m), "No change", Admin, Now);

        Assert.True(revised.IsSuccess);
        Assert.False(revised.Value);
        Assert.Empty(pricing.PriceEditions);
    }

    [Fact]
    public void A_seat_purchase_keeps_its_edition_and_both_prices()
    {
        var pricing = Catalog();
        pricing.ReviseTypePrices(SeatType.Standard, Usd(15m), Usd(150m), "Repricing", Admin, Now);

        var seat = SubscriptionSeat
            .Purchase(
                Guid.NewGuid(),
                SeatType.Standard,
                SeatSourceType.Plan,
                null,
                Usd(15m),
                BillingCycle.Monthly,
                true,
                Admin,
                Now,
                contracted: pricing.ContractedPriceFor(SeatType.Standard)
            )
            .Value;

        Assert.Equal(pricing.ContractedPriceFor(SeatType.Standard).EditionId, seat.ContractedPrice.EditionId);
        Assert.Equal(15m, seat.ContractedPrice.Monthly!.Amount);
        Assert.Equal(150m, seat.ContractedPrice.Yearly!.Amount);
    }

    private static Money Usd(decimal amount) => Money.Create(amount, "USD").Value;

    private static SeatPricing Catalog()
    {
        var pricing = SeatPricing.Seed(Guid.NewGuid(), Now);
        pricing.AddPriceTier(SeatPriceTier.Create(pricing.Id, SeatType.Standard, BillingCycle.Monthly, Usd(12m)).Value);
        pricing.AddPriceTier(SeatPriceTier.Create(pricing.Id, SeatType.Standard, BillingCycle.Yearly, Usd(120m)).Value);
        pricing.AddPriceTier(SeatPriceTier.Create(pricing.Id, SeatType.Portal, BillingCycle.Monthly, Usd(5m)).Value);
        pricing.AddPriceTier(SeatPriceTier.Create(pricing.Id, SeatType.Portal, BillingCycle.Yearly, Usd(50m)).Value);
        return pricing;
    }
}
