using BuildingBlocks.Messaging.PlatformIntegrationEvents;

namespace TaxVision.Subscription.Application.AddOns.Commands.SetAddOnPrices;

/// <summary>Precio mensual/anual nuevo de un add-on: abre una edición de precio nueva (PRC-01). Las altas lo pagan ya;
/// las oficinas vigentes solo con una migración de precio. Exige motivo. PlatformAdmin.</summary>
public sealed record SetAddOnPricesCommand(
    Guid AddOnDefinitionId,
    decimal MonthlyUsd,
    decimal YearlyUsd,
    Guid ActorUserId,
    string? Reason = null,
    PlatformOperatorStamp? Operator = null
);
