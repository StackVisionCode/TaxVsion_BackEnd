using BuildingBlocks.Entitlements;

namespace TaxVision.Subscription.Application.Plans.Queries;

/// <summary>
/// Un plan a la venta para el landing. Los tres últimos campos son aditivos (F10, COM-017): textos en/es del plan, sus
/// módulos con nombre y sus capacidades. El landing viejo sigue leyendo los de siempre.
/// </summary>
public sealed record PlanResponse(
    Guid Id,
    string Code,
    string Name,
    string Description,
    string Tier,
    decimal MonthlyPriceUsd,
    IReadOnlyList<string> SupportedBillingCycles,
    IReadOnlyDictionary<string, decimal> PricesUsdByCycle,
    int MaxUsers,
    int MaxPendingInvitations,
    long StorageQuotaBytes,
    IReadOnlyList<string> EnabledModules,
    int Rank,
    bool IsFeatured,
    EntitlementLabels? Labels = null,
    IReadOnlyList<PlanModuleResponse>? Modules = null,
    IReadOnlyList<PlanCapabilityResponse>? Capabilities = null
);
