using BuildingBlocks.Messaging.TenantIntegrationEvents;
using BuildingBlocks.Tenancy;
using Microsoft.Extensions.Logging;
using TaxVision.Connectors.Application.Abstractions;
using Wolverine.Attributes;

namespace TaxVision.Connectors.Application.Purge;

/// <summary>
/// V2-F5-L11: borra los datos de la oficina purgada y acusa por outbox en la misma unidad; ya confirmado, revoca los
/// grants OAuth en el proveedor (como la purga de buzones del retiro, CON-17). Un reintento borra lo que quede y vuelve
/// a acusar. La oficina de plataforma nunca se purga.
/// </summary>
public static class ConnectorsTenantPurgeConsumer
{
    [NonTransactional]
    public static async Task Handle(
        TenantPurgeRequestedIntegrationEvent msg,
        IConnectorsTenantPurgeParticipant participant,
        IOutboxUnit unit,
        ILogger<ITenantPurgeParticipant> logger,
        CancellationToken ct
    )
    {
        if (msg.PurgedTenantId == PlatformTenant.Id || msg.PurgedTenantId == Guid.Empty)
        {
            logger.LogWarning("Purge run {PurgeRunId} targets the platform tenant; ignored.", msg.PurgeRunId);
            return;
        }

        TenantPurgeOutcome? outcome = null;
        await unit.RunAsync(
            async (outbox, token) =>
            {
                outcome = await participant.PurgeAsync(msg.PurgedTenantId, token);
                await outbox.PublishAsync(
                    TenantPurgeAcknowledgement.For(msg, participant.Service, outcome, DateTime.UtcNow)
                );
                return true;
            },
            ct
        );

        var revoked = await participant.RevokeProviderGrantsAsync(ct);

        logger.LogInformation(
            "Purge run {PurgeRunId} attempt {Attempt}: deleted {DeletedRecords} row(s) of tenant {TenantId}; revoked {Revoked} provider grant(s).",
            msg.PurgeRunId,
            msg.Attempt,
            outcome?.DeletedRecords,
            msg.PurgedTenantId,
            revoked
        );
    }
}
