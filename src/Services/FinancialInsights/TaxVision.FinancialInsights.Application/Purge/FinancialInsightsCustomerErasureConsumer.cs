using BuildingBlocks.Messaging.CustomerIntegrationEvents;
using BuildingBlocks.Persistence;
using BuildingBlocks.Tenancy;
using Microsoft.Extensions.Logging;

namespace TaxVision.FinancialInsights.Application.Purge;

/// <summary>
/// PB-07: borra los estados de cuenta del cliente borrado y todo lo extraído de ellos, y acusa a Customer en la misma
/// transacción (outbox). Idempotente: un reintento no borra nada y vuelve a acusar.
/// </summary>
public sealed class FinancialInsightsCustomerErasureConsumer
{
    public static async Task<CustomerErasureStepCompletedIntegrationEvent?> Handle(
        CustomerErasureRequestedIntegrationEvent message,
        ICustomerErasureParticipant participant,
        IUnitOfWork unitOfWork,
        ILogger<FinancialInsightsCustomerErasureConsumer> logger,
        CancellationToken ct
    )
    {
        if (message.TenantId == PlatformTenant.Id || message.TenantId == Guid.Empty || message.CustomerId == Guid.Empty)
        {
            logger.LogWarning("Customer erasure {ErasureId} ignored: invalid tenant or customer.", message.ErasureId);
            return null;
        }

        var outcome = await participant.EraseAsync(message.TenantId, message.CustomerId, ct);
        await unitOfWork.SaveChangesAsync(ct);

        logger.LogInformation(
            "Customer erasure {ErasureId} (attempt {Attempt}) anonymized {Anonymized} and deleted {Deleted} Financial Insights rows.",
            message.ErasureId,
            message.Attempt,
            outcome.AnonymizedRecords,
            outcome.DeletedRecords
        );
        return CustomerErasureAcknowledgement.For(message, participant.Service, outcome, DateTime.UtcNow);
    }
}
