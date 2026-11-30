using BuildingBlocks.Domain;
using TaxVision.Subscription.Domain.ValueObjects;

namespace TaxVision.Subscription.Domain.AddOns;

/// <summary>Un tramo congelado de una <see cref="AddOnPriceEdition"/>. Entidad hija: Id del dominio.</summary>
public sealed class AddOnPriceEditionTier : BaseEntity
{
    private AddOnPriceEditionTier() { }

    public Guid AddOnPriceEditionId { get; private set; }
    public BillingCycle BillingCycle { get; private set; }
    public int MinQuantity { get; private set; }
    public int? MaxQuantity { get; private set; }
    public Money UnitAmount { get; private set; } = null!;

    public PriceTierTerms Terms => new(BillingCycle, MinQuantity, MaxQuantity, UnitAmount);

    internal static AddOnPriceEditionTier Of(Guid editionId, PriceTierTerms terms) =>
        new()
        {
            AddOnPriceEditionId = editionId,
            BillingCycle = terms.Cycle,
            MinQuantity = terms.MinQuantity,
            MaxQuantity = terms.MaxQuantity,
            // Copia propia: Money es owned type y EF no comparte una instancia entre filas.
            UnitAmount = Money.Create(terms.UnitAmount.Amount, terms.UnitAmount.Currency).Value,
        };
}
