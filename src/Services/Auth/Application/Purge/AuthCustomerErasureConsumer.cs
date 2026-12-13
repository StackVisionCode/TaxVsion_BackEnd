using BuildingBlocks.Messaging.CustomerIntegrationEvents;
using BuildingBlocks.Persistence;
using BuildingBlocks.Tenancy;
using Microsoft.Extensions.Logging;

namespace TaxVision.Auth.Application.Purge;

/// <summary>
/// PB-07: anonimiza las cuentas de portal del cliente borrado y acusa a Customer en la misma transacción (outbox).
/// Idempotente.
/// </summary>
public static class AuthCustomerErasureConsumer
{
    public static async Task<CustomerErasureStepCompletedIntegrationEvent?> Handle(
        CustomerErasureRequestedIntegrationEvent msg,
        ICustomerErasureParticipant participant,
        IUnitOfWork unitOfWork,
        ILogger<ICustomerErasureParticipant> logger,
        CancellationToken ct
    )
    {
        if (msg.TenantId == PlatformTenant.Id || msg.TenantId == Guid.Empty || msg.CustomerId == Guid.Empty)
        {
            logger.LogWarning("Customer erasure {ErasureId} ignored: invalid tenant or customer.", msg.ErasureId);
            return null;
        }

        var outcome = await participant.EraseAsync(msg.TenantId, msg.CustomerId, ct);
        await unitOfWork.SaveChangesAsync(ct);

        logger.LogInformation(
            "Customer erasure {ErasureId} attempt {Attempt}: anonymized {AnonymizedRecords} and deleted {DeletedRecords} Auth row(s).",
            msg.ErasureId,
            msg.Attempt,
            outcome.AnonymizedRecords,
            outcome.DeletedRecords
        );
        return CustomerErasureAcknowledgement.For(msg, participant.Service, outcome, DateTime.UtcNow);
    }
}
