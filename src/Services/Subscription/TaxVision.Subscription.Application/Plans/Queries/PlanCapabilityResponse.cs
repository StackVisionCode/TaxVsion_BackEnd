using BuildingBlocks.Entitlements;

namespace TaxVision.Subscription.Application.Plans.Queries;

/// <summary>
/// Una clave del registro con el valor que da el plan. Ilimitado viaja como estado (<c>Unlimited</c>), nunca como
/// número; sin máximos técnicos.
/// </summary>
public sealed record PlanCapabilityResponse(
    string Key,
    string Kind,
    string? Unit,
    string Period,
    CapabilityValueResponse Value,
    EntitlementLabels Labels
);
