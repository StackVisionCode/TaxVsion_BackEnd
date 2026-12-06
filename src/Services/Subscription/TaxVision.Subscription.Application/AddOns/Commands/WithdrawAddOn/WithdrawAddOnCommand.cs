using BuildingBlocks.Messaging.PlatformIntegrationEvents;

namespace TaxVision.Subscription.Application.AddOns.Commands.WithdrawAddOn;

/// <summary>
/// Deja de vender un add-on publicado. Lo que las oficinas ya compraron sigue como está: no se corta ni se cancela
/// nada. El motivo es obligatorio.
/// </summary>
public sealed record WithdrawAddOnCommand(
    Guid AddOnDefinitionId,
    string? Reason,
    Guid ActorUserId,
    PlatformOperatorStamp? Operator = null
);
