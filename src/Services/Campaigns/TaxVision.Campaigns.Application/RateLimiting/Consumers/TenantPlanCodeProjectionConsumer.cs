using BuildingBlocks.Common;
using BuildingBlocks.Messaging.RateLimiting;
using BuildingBlocks.Messaging.SubscriptionIntegrationEvents;
using BuildingBlocks.Persistence;
using BuildingBlocks.RateLimiting;
using Microsoft.Extensions.Logging;
using TaxVision.Campaigns.Application.RateLimiting.Abstractions;
using TaxVision.Campaigns.Domain.RateLimiting;

namespace TaxVision.Campaigns.Application.RateLimiting.Consumers;

/// <summary>
/// Delega en el handler compartido de BuildingBlocks (plan, revisión y módulos). PB2: antes, en la misma unidad, guarda
/// las claves <c>campaigns.*</c> de la foto y el ancla del mes; el handler compartido confirma todo junto.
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
        using (
            correlation.Push(
                string.IsNullOrWhiteSpace(evt.CorrelationId) ? evt.EventId.ToString("N") : evt.CorrelationId
            )
        )
        {
            // La entidad queda rastreada: el handler compartido la vuelve a leer y la guarda.
            var existing = await repository.GetAsync(evt.TenantId, ct);
            existing?.ApplyEntitlementValues(evt.RevisionNumber, evt.EntitlementValues, evt.CurrentPeriodStartUtc);

            await TenantPlanCodeProjectionHandler.Handle(
                evt,
                repository,
                planCodeCache,
                unitOfWork,
                correlation,
                logger,
                (tenantId, planCode, revision) => Create(evt, tenantId, planCode, revision),
                ct
            );
        }
    }

    private static TenantPlanCodeProjection Create(
        TenantEntitlementsChangedIntegrationEvent evt,
        Guid tenantId,
        string planCode,
        long revision
    )
    {
        var projection = TenantPlanCodeProjection.Create(tenantId, planCode, revision);
        projection.ApplyEntitlementValues(revision, evt.EntitlementValues, evt.CurrentPeriodStartUtc);
        return projection;
    }
}
