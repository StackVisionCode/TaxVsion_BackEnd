using TaxVision.Subscription.Domain.Pricing;

namespace TaxVision.Subscription.Application.Catalog.PriceMigrations;

/// <summary>A qué edición de precio se lleva a las oficinas: la vigente del add-on o del tipo de asiento.</summary>
public sealed record PriceMigrationTarget(
    PriceConceptKind Kind,
    Guid ConceptId,
    string Code,
    string Name,
    IPriceEdition Edition
);
