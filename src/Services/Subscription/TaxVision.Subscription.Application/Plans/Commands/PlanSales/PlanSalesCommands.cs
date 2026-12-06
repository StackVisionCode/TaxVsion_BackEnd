using BuildingBlocks.Messaging.PlatformIntegrationEvents;

namespace TaxVision.Subscription.Application.Plans.Commands.PlanSales;

public sealed record PutPlanOnSaleCommand(Guid PlanId, Guid ActorUserId, PlatformOperatorStamp? Operator = null);

/// <summary>Operación peligrosa: el token de la vista previa y un motivo.</summary>
public sealed record WithdrawPlanFromSaleCommand(
    Guid PlanId,
    Guid ActorUserId,
    string? ConfirmationToken,
    string? Reason,
    PlatformOperatorStamp? Operator = null
);

public sealed record SetPlanSalesRankCommand(
    Guid PlanId,
    int Rank,
    Guid ActorUserId,
    PlatformOperatorStamp? Operator = null
);

public sealed record SetPlanFeaturedCommand(
    Guid PlanId,
    bool IsFeatured,
    Guid ActorUserId,
    PlatformOperatorStamp? Operator = null
);
