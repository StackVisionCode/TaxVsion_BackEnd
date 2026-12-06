using BuildingBlocks.Messaging.PlatformIntegrationEvents;

namespace TaxVision.Subscription.Application.AddOns.Commands.PublishAddOn;

/// <summary>Pone a la venta un add-on en borrador (activación por base, sin desplegar). El motivo es obligatorio.</summary>
public sealed record PublishAddOnCommand(
    Guid AddOnDefinitionId,
    string? Reason,
    Guid ActorUserId,
    PlatformOperatorStamp? Operator = null
);
