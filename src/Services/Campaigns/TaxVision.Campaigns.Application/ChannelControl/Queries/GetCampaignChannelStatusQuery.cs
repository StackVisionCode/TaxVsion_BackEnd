using TaxVision.Campaigns.Application.Campaigns.Channels;
using TaxVision.Campaigns.Application.ChannelControl.Abstractions;
using TaxVision.Campaigns.Application.FreeChannels.Abstractions;
using TaxVision.Campaigns.Domain.Campaigns;
using TaxVision.Campaigns.Domain.ChannelControl;

namespace TaxVision.Campaigns.Application.ChannelControl.Queries;

/// <summary>Estado de Push e In-App de la oficina del JWT.</summary>
public sealed record GetCampaignChannelStatusQuery(Guid TenantId);

public static class GetCampaignChannelStatusHandler
{
    public static async Task<CampaignChannelStatusResponse> Handle(
        GetCampaignChannelStatusQuery query,
        ICampaignChannelControlRepository controls,
        CampaignChannelAvailability availability,
        IFreeChannelLimitsReader policy,
        TimeProvider clock,
        CancellationToken ct
    )
    {
        var now = clock.GetUtcNow().UtcDateTime;
        var stored = await controls.ListAsync(query.TenantId, ct);
        var limits = await policy.GetAsync(ct);
        return new CampaignChannelStatusResponse(
            [
                Describe(stored, CampaignChannel.Push, availability, now),
                Describe(stored, CampaignChannel.InApp, availability, now),
            ],
            limits.Mode.ToString()
        );
    }

    private static CampaignChannelStatusItem Describe(
        IReadOnlyList<CampaignChannelControl> stored,
        CampaignChannel channel,
        CampaignChannelAvailability availability,
        DateTime now
    )
    {
        var control = stored.FirstOrDefault(c => c.Channel == channel);
        var state = control?.EffectiveState(now) ?? CampaignChannelState.Available;
        var until = state == CampaignChannelState.TemporarilyThrottled ? control?.BlockedUntilUtc : null;
        // El motivo solo acompaña a una restricción vigente.
        var reason = state == CampaignChannelState.Available ? null : control?.ReasonCode;
        return new CampaignChannelStatusItem(
            channel.ToString(),
            state.ToString(),
            until,
            availability.IsAvailable(channel),
            reason
        );
    }
}
