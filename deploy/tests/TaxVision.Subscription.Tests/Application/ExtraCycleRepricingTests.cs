using TaxVision.Subscription.Application.Subscriptions;
using TaxVision.Subscription.Domain.Seats;
using TaxVision.Subscription.Domain.ValueObjects;
using TaxVision.Subscription.Tests.Domain;
using TaxVision.Subscription.Tests.TestDoubles;

namespace TaxVision.Subscription.Tests.Application;

// PRC-02 (TenantSubscriptionRenewalJob, cambio de ciclo al fin del período): add-ons y asientos pasan al otro precio
// que la oficina ya tiene guardado. Hoy el job toma el precio vigente del catálogo.
public sealed class ExtraCycleRepricingTests
{
    private static readonly DateTime Now = new(2026, 11, 29, 12, 0, 0, DateTimeKind.Utc);

    [Fact]
    public void An_add_on_switches_cycle_at_the_yearly_price_it_already_has()
    {
        var definition = AddOnPriceEditionTests.Published(
            (BillingCycle.Monthly, 1, null, 10m),
            (BillingCycle.Yearly, 1, null, 100m)
        );
        var addOn = PricedHoldings.AddOn(definition, 10m, BillingCycle.Monthly, Now);
        definition.RevisePrices(Usd(15m), Usd(150m), "Repricing", Guid.Empty, Now);

        var price = ExtraCycleRepricing.AddOnPrice(addOn, BillingCycle.Yearly, definition);

        Assert.Equal(100m, price!.Amount);
    }

    [Fact]
    public void A_seat_switches_cycle_at_the_yearly_price_it_already_has()
    {
        var pricing = SeatPricing.Seed(Guid.NewGuid(), Now);
        pricing.ReviseTypePrices(SeatType.Standard, Usd(12m), Usd(120m), "Initial", Guid.Empty, Now);
        var seat = SubscriptionSeat
            .Purchase(
                Guid.NewGuid(),
                SeatType.Standard,
                SeatSourceType.Plan,
                null,
                Usd(12m),
                BillingCycle.Monthly,
                true,
                Guid.Empty,
                Now,
                contracted: pricing.ContractedPriceFor(SeatType.Standard)
            )
            .Value;
        pricing.ReviseTypePrices(SeatType.Standard, Usd(20m), Usd(200m), "Repricing", Guid.Empty, Now);

        var price = ExtraCycleRepricing.SeatPrice(seat, BillingCycle.Yearly, pricing);

        Assert.Equal(120m, price!.Amount);
    }

    // Una fila sin precios guardados (no debería quedar ninguna tras la migración) sigue usando el catálogo.
    [Fact]
    public void A_seat_without_stored_prices_falls_back_to_the_catalog()
    {
        var pricing = SeatPricing.Seed(Guid.NewGuid(), Now);
        pricing.ReviseTypePrices(SeatType.Standard, Usd(20m), Usd(200m), "Repricing", Guid.Empty, Now);
        var seat = SubscriptionSeat
            .Purchase(
                Guid.NewGuid(),
                SeatType.Standard,
                SeatSourceType.Plan,
                null,
                Usd(12m),
                BillingCycle.Monthly,
                true,
                Guid.Empty,
                Now
            )
            .Value;

        var price = ExtraCycleRepricing.SeatPrice(seat, BillingCycle.Yearly, pricing);

        Assert.Equal(200m, price!.Amount);
    }

    private static Money Usd(decimal amount) => Money.Create(amount, "USD").Value;
}
