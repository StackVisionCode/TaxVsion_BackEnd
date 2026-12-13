using BuildingBlocks.Messaging.CustomerIntegrationEvents;
using BuildingBlocks.Persistence;
using BuildingBlocks.Tenancy;
using Microsoft.Extensions.Logging;

namespace TaxVision.Campaigns.Application.Purge;

/// <summary>
/// PB-07: borra o anonimiza lo del cliente en Campaigns y acusa a Customer por outbox en la misma transacción.
/// Idempotente: un reintento no cambia nada y vuelve a acusar.
/// </summary>
public static class CampaignsCustomerErasureConsumer
{
    public static async Task<CustomerErasureStepCompletedIntegrationEvent?> Handle(
        CustomerErasureRequestedIntegrationEvent evt,
        ICustomerErasureParticipant participant,
        IUnitOfWork unitOfWork,
        TimeProvider clock,
        ILogger<CustomerErasureRequestedIntegrationEvent> logger,
        CancellationToken ct
    )
    {
        if (evt.TenantId == Guid.Empty || evt.TenantId == PlatformTenant.Id || evt.CustomerId == Guid.Empty)
        {
            logger.LogWarning("Customer erasure {ErasureId} ignored: no office or client.", evt.ErasureId);
            return null;
        }

        var outcome = await participant.EraseAsync(evt.TenantId, evt.CustomerId, ct);
        await unitOfWork.SaveChangesAsync(ct);
        logger.LogInformation(
            "Customer erasure {ErasureId} attempt {Attempt}: anonymized {Anonymized}, deleted {Deleted} rows.",
            evt.ErasureId,
            evt.Attempt,
            outcome.AnonymizedRecords,
            outcome.DeletedRecords
        );
        return CustomerErasureAcknowledgement.For(evt, participant.Service, outcome, clock.GetUtcNow().UtcDateTime);
    }
}
