using BuildingBlocks.Messaging.CustomerIntegrationEvents;
using BuildingBlocks.Persistence;
using BuildingBlocks.Tenancy;
using Microsoft.Extensions.Logging;

namespace TaxVision.Sms.Application.Purge;

/// <summary>
/// PB-07: anonimiza los SMS del cliente y acusa a Customer por outbox en la misma transacción. Idempotente: un
/// reintento no cambia nada y vuelve a acusar.
/// </summary>
public sealed class SmsCustomerErasureConsumer
{
    public static async Task<CustomerErasureStepCompletedIntegrationEvent?> Handle(
        CustomerErasureRequestedIntegrationEvent message,
        ICustomerErasureParticipant participant,
        IUnitOfWork unitOfWork,
        ILogger<SmsCustomerErasureConsumer> logger,
        CancellationToken ct
    )
    {
        if (message.TenantId == Guid.Empty || message.TenantId == PlatformTenant.Id || message.CustomerId == Guid.Empty)
        {
            logger.LogWarning("Customer erasure {ErasureId} ignored: no office or client.", message.ErasureId);
            return null;
        }

        var outcome = await participant.EraseAsync(message.TenantId, message.CustomerId, ct);
        await unitOfWork.SaveChangesAsync(ct);
        return CustomerErasureAcknowledgement.For(message, participant.Service, outcome, DateTime.UtcNow);
    }
}
