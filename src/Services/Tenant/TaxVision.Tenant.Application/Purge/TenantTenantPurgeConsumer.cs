using BuildingBlocks.Messaging.TenantIntegrationEvents;
using BuildingBlocks.Persistence;
using BuildingBlocks.Tenancy;
using Microsoft.Extensions.Logging;

namespace TaxVision.Tenant.Application.Purge;

/// <summary>
/// V2-F5-L11: borra los datos de la oficina purgada y acusa a Tenant. El acuse sale como mensaje en cascada, por el
/// outbox de la misma transacción del borrado. Idempotente: un reintento borra lo que quede y vuelve a acusar.
/// <para>Tenant es orquestador y participante: su acuse va al broker y vuelve una sola vez por la cola tenant-events a
/// <see cref="TenantPurgeStepCompletedConsumer"/> (sin ruta local), que no publica nada: no hay bucle.</para>
/// </summary>
public static class TenantTenantPurgeConsumer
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
            "Purge run {RunId} (attempt {Attempt}) deleted {Records} Tenant rows of tenant {TenantId}.",
            evt.PurgeRunId,
            evt.Attempt,
            outcome.DeletedRecords,
            evt.PurgedTenantId
        );
        return TenantPurgeAcknowledgement.For(evt, participant.Service, outcome, DateTime.UtcNow);
    }
}
