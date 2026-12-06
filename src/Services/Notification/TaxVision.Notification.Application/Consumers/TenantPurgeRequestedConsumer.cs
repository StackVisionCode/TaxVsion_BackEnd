using BuildingBlocks.Messaging.TenantIntegrationEvents;
using BuildingBlocks.Persistence;
using BuildingBlocks.Tenancy;
using Microsoft.Extensions.Logging;

namespace TaxVision.Notification.Application.Consumers;

/// <summary>
/// V2-F5-L11: borra lo de la oficina purgada y acusa por outbox en la misma transacción. No avisa a nadie: los avisos
/// de la purga ya salieron (V2-F5-L09). Idempotente: un reintento borra lo que quede y vuelve a acusar.
/// </summary>
public static class TenantPurgeRequestedConsumer
{
    // IUnitOfWork inscribe el borrado y el acuse en la transacción del outbox.
    public static async Task<TenantPurgeStepCompletedIntegrationEvent?> Handle(
        TenantPurgeRequestedIntegrationEvent evt,
        ITenantPurgeParticipant participant,
        IUnitOfWork unitOfWork,
        TimeProvider clock,
        ILogger<TenantPurgeRequestedIntegrationEvent> logger,
        CancellationToken ct
    )
    {
        if (evt.PurgedTenantId == Guid.Empty || evt.PurgedTenantId == PlatformTenant.Id)
        {
            logger.LogWarning(
                "Purge {PurgeRunId} ignored: {TenantId} is not an office.",
                evt.PurgeRunId,
                evt.PurgedTenantId
            );
            return null;
        }

        var outcome = await participant.PurgeAsync(evt.PurgedTenantId, ct);
        await unitOfWork.SaveChangesAsync(ct);
        logger.LogInformation(
            "Purge {PurgeRunId} attempt {Attempt}: deleted {DeletedRecords} rows of tenant {TenantId}.",
            evt.PurgeRunId,
            evt.Attempt,
            outcome.DeletedRecords,
            evt.PurgedTenantId
        );
        return TenantPurgeAcknowledgement.For(evt, participant.Service, outcome, clock.GetUtcNow().UtcDateTime);
    }
}
