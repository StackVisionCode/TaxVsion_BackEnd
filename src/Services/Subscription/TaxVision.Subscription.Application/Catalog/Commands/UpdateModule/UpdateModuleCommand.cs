using BuildingBlocks.Messaging.PlatformIntegrationEvents;

namespace TaxVision.Subscription.Application.Catalog.Commands.UpdateModule;

/// <summary>Categoría y precio de add-on de un módulo. Si cambia el precio de un módulo que ya se vende como add-on,
/// exige motivo: la sombra del add-on abre una edición de precio nueva (PRC-01).</summary>
public sealed record UpdateModuleCommand(
    string Code,
    string Category,
    decimal? AddonPriceMonthlyUsd,
    decimal? AddonPriceYearlyUsd,
    Guid ActorUserId,
    string? Reason = null,
    PlatformOperatorStamp? Operator = null
);
