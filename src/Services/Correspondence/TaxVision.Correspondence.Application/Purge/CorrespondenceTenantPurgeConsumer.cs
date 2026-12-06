using BuildingBlocks.Messaging.TenantIntegrationEvents;
using BuildingBlocks.Persistence;
using BuildingBlocks.Tenancy;
using Microsoft.Extensions.Logging;

namespace TaxVision.Correspondence.Application.Purge;

/// <summary>
/// V2-F5-L11: borra los datos de la oficina purgada y acusa a Tenant. El acuse sale como mensaje en cascada, por el
/// outbox de la misma transacción del borrado. Idempotente: un reintento borra lo que quede y vuelve a acusar.
/// </summary>
public static class CorrespondenceTenantPurgeConsumer
{
    public static async Task<TenantPurgeStepCompletedIntegrationEvent?> Handle(
        TenantPurgeRequestedIntegrationEvent evt,
        ITenantPurgeParticipant participant,
        IUnitOfWork unitOfWork,
        ILogger<TenantPurgeRequestedIntegrationEvent> logger,
        CancellationToken ct
    )
    {
        if (evt.PurgedTenantId == PlatformTenant.Id || evt.PurgedTenantId == Guid.Empty)
        {
            logger.LogWarning("Purge run {RunId} targets the platform tenant; nothing was deleted.", evt.PurgeRunId);
            return null;
        }

        var outcome = await participant.PurgeAsync(evt.PurgedTenantId, ct);
        await unitOfWork.SaveChangesAsync(ct);

        logger.LogInformation(
            "Purge run {RunId} (attempt {Attempt}) deleted {Records} Correspondence rows of tenant {TenantId}.",
            evt.PurgeRunId,
            evt.Attempt,
            outcome.DeletedRecords,
            evt.PurgedTenantId
        );
        return TenantPurgeAcknowledgement.For(evt, participant.Service, outcome, DateTime.UtcNow);
    }
}
