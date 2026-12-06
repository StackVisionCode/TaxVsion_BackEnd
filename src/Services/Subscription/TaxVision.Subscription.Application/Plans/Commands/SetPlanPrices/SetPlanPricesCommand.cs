using BuildingBlocks.Messaging.PlatformIntegrationEvents;

namespace TaxVision.Subscription.Application.Plans.Commands.SetPlanPrices;

/// <summary>Precio mensual/anual nuevo del plan: publica una edición nueva (las altas la pagan ya). Las oficinas
/// vigentes siguen en la suya hasta una migración de suscriptores. Exige motivo. PlatformAdmin.</summary>
public sealed record SetPlanPricesCommand(
    Guid PlanId,
    decimal MonthlyUsd,
    decimal YearlyUsd,
    Guid ActorUserId,
    string? Reason = null,
    PlatformOperatorStamp? Operator = null
);
