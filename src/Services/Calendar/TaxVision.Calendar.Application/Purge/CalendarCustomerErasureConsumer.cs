using BuildingBlocks.Messaging.CustomerIntegrationEvents;
using BuildingBlocks.Persistence;
using BuildingBlocks.Tenancy;
using Microsoft.Extensions.Logging;

namespace TaxVision.Calendar.Application.Purge;

/// <summary>
/// PB-07: quita los datos personales del cliente borrado y acusa a Customer. El acuse sale en cascada, por el outbox
/// de la misma transacción. Idempotente: un reintento no cambia nada y vuelve a acusar.
/// </summary>
public static class CalendarCustomerErasureConsumer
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
                "Erasure {ErasureId} has no valid tenant or customer; nothing was changed.",
                evt.ErasureId
            );
            return null;
        }

        var outcome = await participant.EraseAsync(evt.TenantId, evt.CustomerId, ct);
        await unitOfWork.SaveChangesAsync(ct);

        logger.LogInformation(
            "Erasure {ErasureId} (attempt {Attempt}) anonymized {Anonymized} and deleted {Deleted} Calendar rows.",
            evt.ErasureId,
            evt.Attempt,
            outcome.AnonymizedRecords,
            outcome.DeletedRecords
        );
        return CustomerErasureAcknowledgement.For(evt, participant.Service, outcome, DateTime.UtcNow);
    }
}
