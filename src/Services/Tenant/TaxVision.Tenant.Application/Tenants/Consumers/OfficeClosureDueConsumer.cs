using BuildingBlocks.Common;
using BuildingBlocks.Messaging.SubscriptionIntegrationEvents;
using BuildingBlocks.Persistence;
using Microsoft.Extensions.Logging;
using TaxVision.Tenant.Application.Tenants.Abstractions;

namespace TaxVision.Tenant.Application.Tenants.Consumers;

/// <summary>
/// CP-03 (D-12): Subscription avisa que venció la ventana de exportación de una oficina que canceló o no pagó. Se
/// cierra con el mismo cierre de siempre (retención y purga a los 12 meses). Un replay o una oficina ya cerrada no
/// cambian nada.
/// </summary>
public static class OfficeClosureDueConsumer
{
    public static async Task Handle(
        OfficeClosureDueIntegrationEvent evt,
        ITenantRepository tenants,
        IUnitOfWork unitOfWork,
        ICorrelationContext correlation,
        ILogger<TaxVision.Tenant.Domain.Tenant> logger,
        CancellationToken ct
    )
    {
        using (
            correlation.Push(
                string.IsNullOrWhiteSpace(evt.CorrelationId) ? evt.EventId.ToString("N") : evt.CorrelationId
            )
        )
        {
            var tenant = await tenants.GetByIdAsync(evt.OfficeTenantId, ct);
            if (tenant is null)
            {
                logger.LogWarning("OfficeClosureDue: office {TenantId} not found.", evt.OfficeTenantId);
                return;
            }

            var closed = tenant.CloseBecauseSubscriptionEnded(evt.Cause, DateTime.UtcNow);
            if (closed.IsFailure)
            {
                logger.LogWarning(
                    "OfficeClosureDue: office {TenantId} was not closed: {Code}.",
                    tenant.Id,
                    closed.Error.Code
                );
                return;
            }
            if (!closed.Value)
                return;

            await unitOfWork.SaveChangesAsync(ct);
            logger.LogInformation(
                "OfficeClosureDue: office {TenantId} closed after its export window ({Cause}).",
                tenant.Id,
                evt.Cause
            );
        }
    }
}
