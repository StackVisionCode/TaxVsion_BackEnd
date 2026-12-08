using BuildingBlocks.Messaging.PlatformIntegrationEvents;

namespace TaxVision.Subscription.Application.AddOns.Commands.ReturnAddOnToSale;

/// <summary>Vuelve a vender un add-on retirado, con el precio que tenía. El motivo es obligatorio.</summary>
public sealed record ReturnAddOnToSaleCommand(
    Guid AddOnDefinitionId,
    string? Reason,
    Guid ActorUserId,
    PlatformOperatorStamp? Operator = null
);
