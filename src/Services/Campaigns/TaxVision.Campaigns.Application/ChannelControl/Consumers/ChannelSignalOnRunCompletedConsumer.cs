using BuildingBlocks.Common;
using BuildingBlocks.Messaging.CampaignsIntegrationEvents;
using BuildingBlocks.Persistence;
using TaxVision.Campaigns.Application.ChannelControl.Abstractions;
using TaxVision.Campaigns.Application.FreeChannels.Abstractions;
using TaxVision.Campaigns.Application.Runs.Abstractions;
using TaxVision.Campaigns.Domain.Campaigns;
using TaxVision.Campaigns.Domain.ChannelControl;

namespace TaxVision.Campaigns.Application.ChannelControl.Consumers;

/// <summary>
/// CMP-019: al cerrar un run mira la tasa de tokens inválidos de sus unidades Push. Sobre el umbral restringe el Push
/// de la oficina 24 h (o lo suspende si se repite en 7 días). Nace apagada
/// (se enciende en la política de plataforma) y solo actúa con <c>Enforce</c>. Idempotente por run.
/// </summary>
public static class ChannelSignalOnRunCompletedConsumer
{
    public static async Task Handle(
        CampaignRunCompletedIntegrationEvent evt,
        ICampaignRunRepository runs,
        ICampaignChannelControlRepository controls,
        IUnitOfWork unitOfWork,
        IFreeChannelLimitsReader policy,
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
            var limits = await policy.GetAsync(ct);
            if (!limits.InvalidTokenSignalEnabled || !limits.Enforces)
                return;

            var outcomes = await runs.CountPushTokenOutcomesAsync(evt.TenantId, evt.RunId, ct);
            if (!ChannelSignal.InvalidTokens.IsTrippedBy(outcomes.Attempted, outcomes.Invalid))
                return;

            var now = DateTime.UtcNow;
            var control = await controls.GetAsync(evt.TenantId, CampaignChannel.Push, ct);
            if (control is null)
            {
                control = CampaignChannelControl.Open(evt.TenantId, CampaignChannel.Push, now).Value;
                await controls.AddAsync(control, ct);
            }
            control.ApplyInvalidTokenSignal(evt.RunId, now);
            await unitOfWork.SaveChangesAsync(ct);
        }
    }
}
