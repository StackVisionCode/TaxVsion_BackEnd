using BuildingBlocks.Messaging.PlatformIntegrationEvents;
using BuildingBlocks.Messaging.SubscriptionIntegrationEvents;
using BuildingBlocks.Persistence;
using BuildingBlocks.Results;
using TaxVision.Subscription.Application.Catalog.Audit;
using TaxVision.Subscription.Application.Platform;
using TaxVision.Subscription.Domain.Catalog;
using Wolverine;

namespace TaxVision.Subscription.Application.Catalog.Capabilities;

/// <summary>Cierre común de pausar y reanudar: auditoría de catálogo, guardar y después avisar y recorrer oficinas.</summary>
public static class CapabilitySwitch
{
    public static async Task<Result> CommitAsync(
        CapabilityAvailability capability,
        object? before,
        string action,
        Guid actorUserId,
        string reason,
        PlatformOperatorActionRecordedIntegrationEvent? operatorAudit,
        IUnitOfWork unitOfWork,
        ICatalogAuditLog audit,
        string correlationId,
        IMessageBus bus,
        DateTime nowUtc,
        CancellationToken ct
    )
    {
        await CatalogAudit.RecordAsync(
            audit,
            CatalogAuditActor.ForUser(actorUserId),
            action,
            CatalogAuditViews.Target(capability),
            before,
            CatalogAuditViews.Of(capability),
            reason,
            correlationId,
            nowUtc,
            ct
        );
        await unitOfWork.SaveChangesAsync(ct);

        await bus.PublishAsync(
            new CatalogChangedIntegrationEvent
            {
                ChangeKind = action,
                EntityId = capability.Id,
                EntityCode = capability.Key,
                CorrelationId = correlationId,
            }
        );
        await SubscriptionOperatorAudit.PublishAsync(bus, operatorAudit);
        await bus.PublishAsync(new SyncCapabilityPauseCommand());
        return Result.Success();
    }
}
