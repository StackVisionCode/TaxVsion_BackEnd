using TaxVision.Subscription.Domain.AddOns;
using TaxVision.Subscription.Domain.Seats;
using TaxVision.Subscription.Domain.ValueObjects;

namespace TaxVision.Subscription.Application.Subscriptions;

/// <summary>
/// PRC-02: al cambiar de ciclo (mensual↔anual), un add-on o asiento pasa al otro precio que la oficina ya tiene
/// guardado de su edición, no al del catálogo de hoy. Solo una fila sin precios guardados (no debería quedar ninguna
/// tras la migración que los rellenó) sigue usando el catálogo. Null = no hay precio para ese ciclo.
/// </summary>
public static class ExtraCycleRepricing
{
    public static Money? AddOnPrice(TenantAddOn addOn, BillingCycle cycle, AddOnDefinition? catalog)
    {
        if (addOn.ContractedPrice.IsRecorded)
            return addOn.ContractedPrice.For(cycle);

        var price = catalog?.ResolveUnitPrice(cycle, addOn.Quantity);
        return price is { IsSuccess: true } ? price.Value : null;
    }

    public static Money? SeatPrice(SubscriptionSeat seat, BillingCycle cycle, SeatPricing? catalog)
    {
        if (seat.ContractedPrice.IsRecorded)
            return seat.ContractedPrice.For(cycle);

        var price = catalog?.ResolveUnitPrice(seat.Type, cycle);
        return price is { IsSuccess: true } ? price.Value : null;
    }
}
