using BuildingBlocks.Entitlements;

namespace TaxVision.Subscription.Application.AddOns.Queries;

/// <summary>F10 (COM-017): add-ons que el landing muestra sin sesión.</summary>
public sealed record GetPublicAddOnsQuery;

/// <summary>
/// Un add-on público. Lista cerrada de campos: nada de oficinas, ids internos ni máximos técnicos.
/// <see cref="PurchasableOn"/> y <see cref="IncludedIn"/> son códigos de planes a la venta.
/// </summary>
public sealed record PublicAddOnResponse(
    string Code,
    string Category,
    EntitlementLabels Labels,
    decimal? MonthlyUsd,
    decimal? YearlyUsd,
    bool AllowsQuantity,
    string? MutexGroup,
    IReadOnlyList<AddOnGrantResponse> Grants,
    IReadOnlyList<string> PurchasableOn,
    IReadOnlyList<string> IncludedIn,
    /// <summary>Partes en pausa que se muestran como "Coming soon".</summary>
    IReadOnlyList<string>? ComingSoonKeys = null
);
