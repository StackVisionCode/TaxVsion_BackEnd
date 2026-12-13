using BuildingBlocks.Messaging.CustomerIntegrationEvents;
using BuildingBlocks.Persistence;
using BuildingBlocks.Tenancy;
using Microsoft.Extensions.Logging;

namespace TaxVision.CloudStorage.Application.Purge;

/// <summary>
/// PB-07: borra los archivos de un cliente borrado ("Delete client") y acusa a Customer. El acuse sale en cascada,
/// por el outbox de la misma transacción. Idempotente: un reintento borra lo que quede y vuelve a acusar.
/// </summary>
public static class CloudStorageCustomerErasureConsumer
{
    public static async Task<CustomerErasureStepCompletedIntegrationEvent?> Handle(
        CustomerErasureRequestedIntegrationEvent evt,
        ICustomerErasureParticipant participant,
        IUnitOfWork unitOfWork,
        ILogger<CustomerErasureRequestedIntegrationEvent> logger,
        CancellationToken ct
    )
    {
        if (evt.TenantId == PlatformTenant.Id || evt.TenantId == Guid.Empty || evt.CustomerId == Guid.Empty)
        {
            logger.LogWarning(
                "Erasure {ErasureId} has no valid tenant or customer; nothing was erased.",
                evt.ErasureId
            );
            return null;
        }

        var outcome = await participant.EraseAsync(evt.TenantId, evt.CustomerId, ct);
        await unitOfWork.SaveChangesAsync(ct);

        logger.LogInformation(
            "Erasure {ErasureId} (attempt {Attempt}) deleted {Records} CloudStorage rows and {Files} files of customer {CustomerId}.",
            evt.ErasureId,
            evt.Attempt,
            outcome.DeletedRecords,
            outcome.DeletedFiles,
            evt.CustomerId
        );
        return CustomerErasureAcknowledgement.For(evt, participant.Service, outcome, DateTime.UtcNow);
    }
}
