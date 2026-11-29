using TaxVision.Subscription.Domain.ValueObjects;

namespace TaxVision.Subscription.Domain.Pricing;

/// <summary>Cuándo entra un precio nuevo: la primera renovación del ítem que cae después del aviso.</summary>
public static class PriceChangeSchedule
{
    public static DateTime? FirstRenewalOnOrAfter(IPricedHolding holding, DateTime notBeforeUtc)
    {
        if (holding.PaidThroughUtc is not { } next)
            return null;

        // Tope de seguridad: nunca más de 50 ciclos (un ciclo Custom sin días no avanza).
        for (var guard = 0; next < notBeforeUtc && guard < 50; guard++)
            next = holding.BillingCycle.CalculateNext(next, customDays: 30);
        return next;
    }
}
