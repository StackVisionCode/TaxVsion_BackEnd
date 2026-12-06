using BuildingBlocks.Messaging.TenantIntegrationEvents;
using BuildingBlocks.Persistence;
using BuildingBlocks.Tenancy;
using Microsoft.Extensions.Logging;

namespace TaxVision.FinancialInsights.Application.Purge;

/// <summary>
/// V2-F5-L11: borra los datos de la oficina purgada y acusa en la misma transacción (outbox). Idempotente: un
/// reintento borra lo que quede y vuelve a acusar.
/// </summary>
public sealed class FinancialInsightsTenantPurgeConsumer
{
    public static async Task<TenantPurgeStepCompletedIntegrationEvent?> Handle(
        TenantPurgeRequestedIntegrationEvent message,
        ITenantPurgeParticipant participant,
        IUnitOfWork unitOfWork,
        ILogger<FinancialInsightsTenantPurgeConsumer> logger,
        CancellationToken ct
    )
    {
        if (message.PurgedTenantId == PlatformTenant.Id || message.PurgedTenantId == Guid.Empty)
        {
            logger.LogWarning("Tenant purge ignored for the platform tenant (run {PurgeRunId}).", message.PurgeRunId);
            return null;
        }

        var outcome = await participant.PurgeAsync(message.PurgedTenantId, ct);
        await unitOfWork.SaveChangesAsync(ct);
        return TenantPurgeAcknowledgement.For(message, participant.Service, outcome, DateTime.UtcNow);
    }
}
