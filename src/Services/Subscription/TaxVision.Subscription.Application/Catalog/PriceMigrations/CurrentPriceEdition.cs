using TaxVision.Subscription.Domain.Pricing;
using TaxVision.Subscription.Domain.ValueObjects;

namespace TaxVision.Subscription.Application.Catalog.PriceMigrations;

/// <summary>La edición vigente leída del catálogo (sus tramos son los de hoy), para la vista previa sin otra lectura.</summary>
public sealed class CurrentPriceEdition(Guid id, int version, Func<int, ContractedPrice> priceFor) : IPriceEdition
{
    public Guid Id { get; } = id;
    public int Version { get; } = version;

    public ContractedPrice ContractedPriceFor(int quantity) => priceFor(quantity);
}
