using BuildingBlocks.Messaging.PlatformIntegrationEvents;

namespace TaxVision.Subscription.Application.Seats.Commands.SetSeatPrices;

/// <summary>Precio mensual/anual nuevo de un tipo de asiento en el catálogo GLOBAL: abre una edición de precio nueva
/// (PRC-01). Las altas lo pagan ya; las vigentes solo con una migración de precio. Exige motivo. PlatformAdmin.</summary>
public sealed record SetSeatPricesCommand(
    string SeatType,
    decimal MonthlyUsd,
    decimal YearlyUsd,
    Guid ActorUserId,
    string? Reason = null,
    PlatformOperatorStamp? Operator = null
);
