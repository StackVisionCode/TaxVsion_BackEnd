using BuildingBlocks.Common;
using BuildingBlocks.Messaging.CampaignsIntegrationEvents;
using TaxVision.Campaigns.Application.Runs.Abstractions;
using Wolverine;

namespace TaxVision.Campaigns.Application.FreeChannels.Consumers;

/// <summary>
/// CMP-014: al cerrar el run (también por el barrido) confirma en la cuota los destinatarios Push e In-App aceptados y
/// libera lo demás. Idempotente: el libro no confirma dos veces la misma reserva.
/// </summary>
public static class CommitFreeChannelQuotaOnRunCompletedConsumer
{
    public static async Task Handle(
        CampaignRunCompletedIntegrationEvent evt,
        ICampaignRunRepository runs,
        FreeChannelQuota quota,
        IMessageBus bus,
        ICorrelationContext correlation,
        CancellationToken ct
    )
    {
        using (
            correlation.Push(
                string.IsNullOrWhiteSpace(evt.CorrelationId) ? evt.EventId.ToString("N") : evt.CorrelationId!
            )
        )
        {
            var accepted = await runs.CountAcceptedFreeChannelUnitsAsync(evt.TenantId, evt.RunId, ct);
            var messages = await quota.CommitAsync(evt.TenantId, evt.RunId, accepted, ct);
            await messages.PublishAsync(bus);
        }
    }
}
