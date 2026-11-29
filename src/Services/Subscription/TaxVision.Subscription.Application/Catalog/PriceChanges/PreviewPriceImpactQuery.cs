using TaxVision.Subscription.Domain.Pricing;

namespace TaxVision.Subscription.Application.Catalog.PriceChanges;

/// <summary>
/// PRICE-GAP-12: qué pasaría con este precio nuevo, sin cambiar nada. <paramref name="Key"/> es el Id del plan o del
/// add-on, o el tipo de asiento.
/// </summary>
public sealed record PreviewPriceImpactQuery(PriceConceptKind Kind, string Key, decimal MonthlyUsd, decimal YearlyUsd);
