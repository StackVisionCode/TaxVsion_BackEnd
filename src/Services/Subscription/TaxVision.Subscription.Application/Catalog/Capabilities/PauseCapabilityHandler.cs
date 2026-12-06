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
/// Pausa una capacidad: deja de funcionar para todas las oficinas, sale de la venta y los add-ons que solo la dan
/// dejan de cobrarse. El recorrido por oficinas sale después de guardar.
/// </summary>
public static class PauseCapabilityHandler
{
    public static async Task<Result> Handle(
        PauseCapabilityCommand command,
        ICapabilityAvailabilityRepository capabilities,
        IModuleRepository modules,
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
        var pausable = await CapabilityCatalog.FindPausableAsync(command.Key, modules, ct);
        if (pausable.IsFailure)
            return pausable;

        var nowUtc = DateTime.UtcNow;
        var trimmedReason = command.Reason!.Trim();
        var capability = await capabilities.GetByKeyForUpdateAsync(pausable.Value.Key, ct);
        var before = capability is null ? null : CatalogAuditViews.Of(capability);
        if (capability is null)
        {
            var created = CapabilityAvailability.PauseNew(
                pausable.Value.Key,
                trimmedReason,
                command.ActorUserId,
                nowUtc
            );
            if (created.IsFailure)
                return created;
            capability = created.Value;
            await capabilities.AddAsync(capability, ct);
        }
        else
        {
            var paused = capability.Pause(trimmedReason, command.ActorUserId, nowUtc);
            if (paused.IsFailure)
                return paused;
        }

        var operatorAudit = SubscriptionOperatorAudit.ForCatalog(
            command.Operator,
            CapabilityActions.Paused,
            CatalogAuditViews.Target(capability),
            trimmedReason
        );
        if (operatorAudit.IsFailure)
            return operatorAudit;

        return await CapabilitySwitch.CommitAsync(
            capability,
            before,
            CapabilityActions.Paused,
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
