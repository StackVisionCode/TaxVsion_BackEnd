using BuildingBlocks.Entitlements;

namespace TaxVision.Subscription.Application.AddOns.Queries;

/// <summary>
/// Un add-on que la oficina puede comprar. Los tres últimos campos son aditivos (F9/F10): lo que concede, sus textos
/// en/es y si se compra por cantidad. Inv. 08 suma el tope por compra, el grupo visible y el orden. Un cliente viejo
/// los ignora.
/// </summary>
public sealed record AvailableAddOnResponse(
    string Code,
    string Name,
    string Description,
    string Category,
    decimal? MonthlyUsd,
    decimal? YearlyUsd,
    string? MutexGroup,
    IReadOnlyList<string> Modules,
    IReadOnlyList<AddOnGrantResponse>? Grants = null,
    EntitlementLabels? Labels = null,
    bool AllowsQuantity = false,
    int? MaxQuantityPerPurchase = null,
    string? DisplayCategory = null,
    int SortOrder = 0,
    /// <summary>Partes en pausa que se muestran como "Coming soon".</summary>
    IReadOnlyList<string>? ComingSoonKeys = null
);
