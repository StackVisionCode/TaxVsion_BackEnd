using TaxVision.Subscription.Domain.AddOns;
using TaxVision.Subscription.Domain.Subscriptions;
using TaxVision.Subscription.Domain.ValueObjects;

namespace TaxVision.Subscription.Application.AddOns;

/// <summary>
/// Bruto de la renovación de un add-on: precio × cantidad. Si la renovación termina con el período vigente de la base
/// y empieza dentro de él (add-on reanudado tras una pausa), se cobra solo esa parte, como una compra a mitad de período.
/// </summary>
public static class AddOnRenewalPricing
{
    public static long GrossCents(TenantAddOn addOn, TenantSubscription subscription, DateTime newPeriodEndUtc)
    {
        var full = Money.Create(addOn.UnitPrice.Amount * addOn.Quantity, addOn.UnitPrice.Currency).Value;
        if (newPeriodEndUtc != subscription.CurrentPeriodEndUtc)
            return Cents(full);

        var part = ProrationCalculator.InitialPeriod(
            full,
            subscription.CurrentPeriodStartUtc,
            subscription.CurrentPeriodEndUtc,
            addOn.CurrentPeriodEndUtc
        );
        return Cents(part.IsSuccess ? part.Value : full);
    }

    private static long Cents(Money money) => (long)Math.Round(money.Amount * 100m, MidpointRounding.AwayFromZero);
}
