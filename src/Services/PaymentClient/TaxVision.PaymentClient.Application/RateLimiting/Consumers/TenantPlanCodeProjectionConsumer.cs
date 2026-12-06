using BuildingBlocks.Common;
using BuildingBlocks.Messaging.RateLimiting;
using BuildingBlocks.Messaging.SubscriptionIntegrationEvents;
using BuildingBlocks.Persistence;
using BuildingBlocks.RateLimiting;
using Microsoft.Extensions.Logging;
using TaxVision.PaymentClient.Application.Abstractions;
using TaxVision.PaymentClient.Application.RateLimiting.Abstractions;
using TaxVision.PaymentClient.Application.Recurring;
using TaxVision.PaymentClient.Domain.RateLimiting;

namespace TaxVision.PaymentClient.Application.RateLimiting.Consumers;

/// <summary>RateLimit Fase 2 — delega en el handler compartido de BuildingBlocks. GAP-44: si la oficina recupera el
/// plan, antes omite los períodos de sus recurrentes que vencieron sin plan (se cobra desde el siguiente).</summary>
public static class TenantPlanCodeProjectionConsumer
{
    public static async Task Handle(
        TenantEntitlementsChangedIntegrationEvent evt,
        ITenantPlanCodeProjectionRepository repository,
        ITenantRecurringPaymentRepository plans,
        ITenantPlanCodeCacheInvalidator planCodeCache,
        IUnitOfWork unitOfWork,
        ICorrelationContext correlation,
        ILogger<TenantPlanCodeProjection> logger,
        CancellationToken ct
    )
    {
        // Mismo criterio que ApplyIfNewer: un aviso más viejo que el aplicado no cambia nada.
        var existing = await repository.GetAsync(evt.TenantId, ct);
        var recoversPlan =
            existing is { EnabledModules.Count: 0 }
            && evt.RevisionNumber >= existing.RevisionNumber
            && evt.ExtractEnabledModules().Length > 0;
        if (recoversPlan)
            await OverduePeriodSkipper.SkipPeriodsDueAsync(plans, evt.TenantId, DateTime.UtcNow, ct);

        // El handler compartido guarda la proyección y los períodos omitidos en el mismo SaveChanges.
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
    }
}
