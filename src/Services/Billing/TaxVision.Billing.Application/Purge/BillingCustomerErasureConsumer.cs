using BuildingBlocks.Messaging.CustomerIntegrationEvents;
using BuildingBlocks.Persistence;
using BuildingBlocks.Tenancy;
using Microsoft.Extensions.Logging;

namespace TaxVision.Billing.Application.Purge;

/// <summary>
/// PB-07: deja sin datos personales las facturas del cliente borrado y acusa a Customer en la misma transacción
/// (outbox). Idempotente: un reintento no cambia nada y vuelve a acusar.
/// </summary>
public sealed class BillingCustomerErasureConsumer
{
    public static async Task<CustomerErasureStepCompletedIntegrationEvent?> Handle(
        CustomerErasureRequestedIntegrationEvent message,
        ICustomerErasureParticipant participant,
        IUnitOfWork unitOfWork,
        ILogger<BillingCustomerErasureConsumer> logger,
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
            "Customer erasure {ErasureId} (attempt {Attempt}) anonymized {Anonymized} and deleted {Deleted} Billing rows.",
            message.ErasureId,
            message.Attempt,
            outcome.AnonymizedRecords,
            outcome.DeletedRecords
        );
        return CustomerErasureAcknowledgement.For(message, participant.Service, outcome, DateTime.UtcNow);
    }
}
