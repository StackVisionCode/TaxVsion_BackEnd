using BuildingBlocks.Common;
using BuildingBlocks.Persistence;
using BuildingBlocks.Results;
using TaxVision.Subscription.Application.Abstractions;
using TaxVision.Subscription.Application.Catalog.Audit;
using TaxVision.Subscription.Application.Platform;
using TaxVision.Subscription.Domain.Catalog;
using Wolverine;

namespace TaxVision.Subscription.Application.Catalog.Capabilities;

/// <summary>
/// Reanuda una capacidad: vuelve a funcionar y a venderse, y los add-ons en pausa vuelven con su fecha corrida.
/// </summary>
public static class ResumeCapabilityHandler
{
    public static async Task<Result> Handle(
        ResumeCapabilityCommand command,
        ICapabilityAvailabilityRepository capabilities,
        IUnitOfWork unitOfWork,
        ICatalogAuditLog audit,
        ICorrelationContext correlation,
        IMessageBus bus,
        CancellationToken ct
    )
    {
        var reason = CatalogReason.Validate(command.Reason);
        if (reason.IsFailure)
            return reason;

        var capability = await capabilities.GetByKeyForUpdateAsync(command.Key.Trim(), ct);
        if (capability is null)
            return Result.Failure(new Error(CapabilityAvailability.NotPausedCode, "The capability is not paused."));

        var nowUtc = DateTime.UtcNow;
        var trimmedReason = command.Reason!.Trim();
        var before = CatalogAuditViews.Of(capability);
        var resumed = capability.Resume(trimmedReason, command.ActorUserId, nowUtc);
        if (resumed.IsFailure)
            return resumed;

        var operatorAudit = SubscriptionOperatorAudit.ForCatalog(
            command.Operator,
            CapabilityActions.Resumed,
            CatalogAuditViews.Target(capability),
            trimmedReason
        );
        if (operatorAudit.IsFailure)
            return operatorAudit;

        return await CapabilitySwitch.CommitAsync(
            capability,
            before,
            CapabilityActions.Resumed,
            command.ActorUserId,
            trimmedReason,
            operatorAudit.Value,
            unitOfWork,
            audit,
            correlation.CorrelationId,
            bus,
            nowUtc,
            ct
        );
    }
}
