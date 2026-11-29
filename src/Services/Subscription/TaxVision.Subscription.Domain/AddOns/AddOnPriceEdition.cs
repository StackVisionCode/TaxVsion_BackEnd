using BuildingBlocks.Domain;
using TaxVision.Subscription.Domain.Pricing;
using TaxVision.Subscription.Domain.ValueObjects;

namespace TaxVision.Subscription.Domain.AddOns;

/// <summary>
/// PRC-01: una edición de precio de un add-on. Inmutable: guarda sus tramos tal como quedaron y nunca se edita. Las
/// compras guardan su Id; un precio nuevo abre otra. Entidad hija de <see cref="AddOnDefinition"/> (Id del dominio:
/// su configuración EF usa <c>ValueGeneratedNever()</c>).
/// </summary>
public sealed class AddOnPriceEdition : BaseEntity, IPriceEdition
{
    private readonly List<AddOnPriceEditionTier> _tiers = [];

    private AddOnPriceEdition() { }

    public Guid AddOnDefinitionId { get; private set; }
    public int Version { get; private set; }
    public DateTime EffectiveFromUtc { get; private set; }
    public string? Reason { get; private set; }

    [UserReference(UserReferenceKind.Provenance)]
    public Guid CreatedBy { get; private set; }

    public IReadOnlyCollection<AddOnPriceEditionTier> Tiers => _tiers;

    internal static AddOnPriceEdition Open(
        Guid addOnDefinitionId,
        int version,
        IReadOnlyList<PriceTierTerms> tiers,
        string? reason,
        Guid actorUserId,
        DateTime nowUtc
    )
    {
        var edition = new AddOnPriceEdition
        {
            AddOnDefinitionId = addOnDefinitionId,
            Version = version,
            EffectiveFromUtc = nowUtc,
            Reason = string.IsNullOrWhiteSpace(reason) ? null : reason.Trim(),
            CreatedBy = actorUserId,
        };
        foreach (var tier in tiers)
            edition._tiers.Add(AddOnPriceEditionTier.Of(edition.Id, tier));
        return edition;
    }

    public Money? UnitPriceFor(BillingCycle cycle, int quantity)
    {
        foreach (var tier in _tiers)
        {
            if (tier.Terms.Covers(cycle, quantity))
                return tier.UnitAmount;
        }

        return null;
    }

    public ContractedPrice ContractedPriceFor(int quantity) =>
        new(Id, UnitPriceFor(BillingCycle.Monthly, quantity), UnitPriceFor(BillingCycle.Yearly, quantity));
}
