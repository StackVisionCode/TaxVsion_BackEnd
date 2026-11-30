namespace TaxVision.Subscription.Application.Entitlements.Queries;

/// <summary>Catálogo tipado de claves. <c>IncludeTechnical</c> solo para PlatformAdmin.</summary>
public sealed record GetEntitlementCatalogQuery(bool IncludeTechnical);
