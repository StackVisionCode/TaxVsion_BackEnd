using BuildingBlocks.Common;
using BuildingBlocks.Messaging.RateLimiting;
using BuildingBlocks.Messaging.SubscriptionIntegrationEvents;
using BuildingBlocks.Persistence;
using BuildingBlocks.RateLimiting;
using Microsoft.Extensions.Logging;
using TaxVision.Tenant.Application.RateLimiting.Abstractions;
using TaxVision.Tenant.Domain.RateLimiting;

namespace TaxVision.Tenant.Application.RateLimiting.Consumers;

/// <summary>
/// RateLimit Fase 2 — delega plan y módulos en el handler compartido de BuildingBlocks. V2-F5-L03: después aplica el
/// estado comercial y la retención de cobro, solo si el aviso es el de la revisión que quedó vigente.
/// </summary>
public static class TenantPlanCodeProjectionConsumer
{
    public static async Task Handle(
        TenantEntitlementsChangedIntegrationEvent evt,
        ITenantPlanCodeProjectionRepository repository,
        ITenantPlanCodeCacheInvalidator planCodeCache,
        IUnitOfWork unitOfWork,
        ICorrelationContext correlation,
        ILogger<TenantPlanCodeProjection> logger,
        CancellationToken ct
    )
    {
        await TenantPlanCodeProjectionHandler.Handle(
            evt,
            repository,
            planCodeCache,
            unitOfWork,
            correlation,
            logger,
            TenantPlanCodeProjection.Create,
            ct
        );

        var projection = await repository.GetAsync(evt.TenantId, ct);
        if (
            projection is not null
            && projection.ApplyCommercial(
                evt.RevisionNumber,
                evt.SubscriptionStatus,
                evt.IsBillingHeld,
                evt.BillingHeldAtUtc
            )
        )
            await unitOfWork.SaveChangesAsync(ct);
    }
}
