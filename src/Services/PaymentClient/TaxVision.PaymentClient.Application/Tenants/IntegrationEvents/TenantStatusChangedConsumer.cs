using BuildingBlocks.Common;
using BuildingBlocks.Messaging;
using BuildingBlocks.Persistence;
using TaxVision.PaymentClient.Application.Abstractions;
using TaxVision.PaymentClient.Application.Recurring;

namespace TaxVision.PaymentClient.Application.Tenants.IntegrationEvents;

/// <summary>Mantiene la proyección local al día para que <c>TenantStatusGateMiddleware</c>
/// pueda rechazar tenants Suspended/Closed sin ir a Auth.</summary>
public static class TenantStatusChangedConsumer
{
    public static async Task Handle(
        TenantStatusChangedIntegrationEvent evt,
        ITenantRegistry tenants,
        ITenantRecurringPaymentRepository plans,
        IUnitOfWork unitOfWork,
        ICorrelationContext correlation,
        CancellationToken ct
    )
    {
        var correlationId = string.IsNullOrWhiteSpace(evt.CorrelationId)
            ? evt.EventId.ToString("N")
            : evt.CorrelationId;

        using (correlation.Push(correlationId))
        {
            var nowUtc = DateTime.UtcNow;
            var tenant = await tenants.GetByIdAsync(evt.ChangedTenantId, ct);
            // Sin proyección los cobros no se frenaron: no hay períodos que omitir.
            var couldOperate = tenant?.CanOperate() ?? true;

            await tenants.UpdateStatusAsync(
                evt.ChangedTenantId,
                evt.Status,
                evt.IsActive,
                nowUtc,
                evt.TenantVersion,
                ct
            );

            if (!couldOperate && tenant!.CanOperate())
                await OverduePeriodSkipper.SkipPeriodsDueAsync(plans, tenant.Id, nowUtc, ct);

            await unitOfWork.SaveChangesAsync(ct);
        }
    }
}
