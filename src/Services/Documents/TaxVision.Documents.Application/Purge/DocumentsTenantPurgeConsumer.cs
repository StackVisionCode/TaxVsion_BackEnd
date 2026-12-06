using BuildingBlocks.Messaging.TenantIntegrationEvents;
using BuildingBlocks.Persistence;
using BuildingBlocks.Tenancy;
using Microsoft.Extensions.Logging;
using Wolverine;

namespace TaxVision.Documents.Application.Purge;

/// <summary>
/// V2-F5-L11: borra los datos de la oficina purgada y acusa por outbox en la misma transacción. Un reintento borra lo
/// que quede y vuelve a acusar. La oficina de plataforma nunca se purga.
/// </summary>
public static class DocumentsTenantPurgeConsumer
{
    public static async Task Handle(
        TenantPurgeRequestedIntegrationEvent msg,
        ITenantPurgeParticipant participant,
        IUnitOfWork unitOfWork,
        IMessageBus bus,
        ILogger<ITenantPurgeParticipant> logger,
        CancellationToken ct
    )
    {
        if (msg.PurgedTenantId == PlatformTenant.Id || msg.PurgedTenantId == Guid.Empty)
        {
            logger.LogWarning("Purge run {PurgeRunId} targets the platform tenant; ignored.", msg.PurgeRunId);
            return;
        }

        var outcome = await participant.PurgeAsync(msg.PurgedTenantId, ct);
        await unitOfWork.SaveChangesAsync(ct);
        await bus.PublishAsync(TenantPurgeAcknowledgement.For(msg, participant.Service, outcome, DateTime.UtcNow));

        logger.LogInformation(
            "Purge run {PurgeRunId} attempt {Attempt}: deleted {DeletedRecords} row(s) of tenant {TenantId}.",
            msg.PurgeRunId,
            msg.Attempt,
            outcome.DeletedRecords,
            msg.PurgedTenantId
        );
    }
}
