namespace TaxVision.Subscription.Application.Catalog.PriceChanges;

/// <summary>Vista previa del impacto de un precio nuevo: oficinas por edición y lo que pagan hoy y pagarían.</summary>
public sealed record PriceImpactPreview(
    string ConceptKind,
    string Code,
    string Name,
    int CurrentEditionVersion,
    bool SamePrice,
    IReadOnlyList<PriceImpactGroup> Editions,
    int TotalOffices,
    long CurrentTotalCents,
    long NewTotalCents,
    string Currency
);
