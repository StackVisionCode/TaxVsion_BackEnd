using BuildingBlocks.Entitlements;

namespace TaxVision.Subscription.Application.Plans.Queries;

/// <summary>Un módulo que trae el plan, con su nombre en/es.</summary>
public sealed record PlanModuleResponse(string Code, EntitlementLabels Labels);
