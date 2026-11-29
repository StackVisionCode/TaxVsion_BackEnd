using TaxVision.Subscription.Domain.AddOns;
using TaxVision.Subscription.Domain.Seats;
using TaxVision.Subscription.Domain.ValueObjects;

namespace TaxVision.Subscription.Tests.TestDoubles;

/// <summary>Add-ons y asientos comprados con sus precios guardados, para las pruebas de cambio de precio.</summary>
public static class PricedHoldings
{
    public static TenantAddOn AddOn(
        AddOnDefinition definition,
        decimal unitPrice,
        BillingCycle cycle,
        DateTime boughtAtUtc,
        Guid? tenantId = null,
        int quantity = 1
    ) =>
        TenantAddOn
            .Purchase(
                tenantId ?? Guid.NewGuid(),
                definition,
                quantity,
                Money.Create(unitPrice, "USD").Value,
                cycle,
                true,
                Guid.Empty,
                boughtAtUtc
            )
            .Value;

    public static SubscriptionSeat Seat(
        SeatPricing pricing,
        SeatType type,
        BillingCycle cycle,
        DateTime periodStartUtc,
        DateTime periodEndUtc,
        Guid? tenantId = null
    )
    {
        var contracted = pricing.ContractedPriceFor(type);
        var seat = SubscriptionSeat
            .Purchase(
                tenantId ?? Guid.NewGuid(),
                type,
                SeatSourceType.Plan,
                null,
                pricing.ResolveUnitPrice(type, cycle).Value,
                cycle,
                true,
                Guid.Empty,
                periodStartUtc,
                contracted: contracted
            )
            .Value;
        seat.Activate(periodStartUtc, periodEndUtc, Guid.Empty, periodStartUtc);
        return seat;
    }
}
