using TaxVision.Subscription.Domain.ValueObjects;

namespace TaxVision.Subscription.Domain.Pricing;

/// <summary>Una edición de precio inmutable (de add-on o de asiento): lo que cobra a una cantidad dada.</summary>
public interface IPriceEdition
{
    Guid Id { get; }
    int Version { get; }

    ContractedPrice ContractedPriceFor(int quantity);
}
