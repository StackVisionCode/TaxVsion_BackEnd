namespace TaxVision.Subscription.Domain.ValueObjects;

/// <summary>Un tramo de precio: ciclo, rango de cantidad y precio unitario. Es la forma que se clona entre ediciones.</summary>
public sealed record PriceTierTerms(BillingCycle Cycle, int MinQuantity, int? MaxQuantity, Money UnitAmount)
{
    public bool Covers(BillingCycle cycle, int quantity) =>
        Cycle == cycle && quantity >= MinQuantity && (MaxQuantity is null || quantity <= MaxQuantity);
}
