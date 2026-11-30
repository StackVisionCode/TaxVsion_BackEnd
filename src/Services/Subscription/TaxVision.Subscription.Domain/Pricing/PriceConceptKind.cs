namespace TaxVision.Subscription.Domain.Pricing;

/// <summary>Qué se vende con precio propio: el plan, un add-on o un tipo de asiento.</summary>
public enum PriceConceptKind
{
    Plan,
    AddOn,
    Seat,
}
