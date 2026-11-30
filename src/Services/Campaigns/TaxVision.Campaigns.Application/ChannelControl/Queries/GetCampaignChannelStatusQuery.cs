using TaxVision.Campaigns.Application.Campaigns.Channels;
using TaxVision.Campaigns.Application.ChannelControl.Abstractions;
using TaxVision.Campaigns.Application.FreeChannels;
using TaxVision.Campaigns.Application.FreeChannels.Abstractions;
using TaxVision.Campaigns.Domain.Campaigns;
using TaxVision.Campaigns.Domain.ChannelControl;

namespace TaxVision.Campaigns.Application.ChannelControl.Queries;

/// <summary>Estado de Push e In-App de la oficina del JWT, con la cuota del mes de cada canal.</summary>
public sealed record GetCampaignChannelStatusQuery(Guid TenantId);

public static class GetCampaignChannelStatusHandler
{
    public static async Task<CampaignChannelStatusResponse> Handle(
        GetCampaignChannelStatusQuery query,
        ICampaignChannelControlRepository controls,
        CampaignChannelAvailability availability,
        IFreeChannelLimitsReader policy,
        FreeChannelQuota quota,
        TimeProvider clock,
        CancellationToken ct
    )
    {
        var now = clock.GetUtcNow().UtcDateTime;
        var stored = await controls.ListAsync(query.TenantId, ct);
        var limits = await policy.GetAsync(ct);
        return new CampaignChannelStatusResponse(
            [
                Describe(
                    stored,
                    CampaignChannel.Push,
                    await availability.IsAvailableAsync(CampaignChannel.Push, ct),
                    await quota.StatusAsync(query.TenantId, CampaignChannel.Push, ct),
                    now
                ),
                Describe(
                    stored,
                    CampaignChannel.InApp,
                    await availability.IsAvailableAsync(CampaignChannel.InApp, ct),
                    await quota.StatusAsync(query.TenantId, CampaignChannel.InApp, ct),
                    now
                ),
            ],
            limits.Mode.ToString()
        );
    }

    private static CampaignChannelStatusItem Describe(
        IReadOnlyList<CampaignChannelControl> stored,
        CampaignChannel channel,
        bool enabled,
        FreeChannelQuotaStatus usage,
        DateTime now
    )
    {
        var control = stored.FirstOrDefault(c => c.Channel == channel);
        var restriction = control?.EffectiveState(now) ?? CampaignChannelState.Available;
        // Una restricción vigente manda; sin ella, el estado derivado de la cuota.
        var state =
            restriction == CampaignChannelState.Available
                ? usage.DerivedState ?? CampaignChannelState.Available
                : restriction;
        var until = state == CampaignChannelState.TemporarilyThrottled ? control?.BlockedUntilUtc : null;
        // El motivo solo acompaña a una restricción vigente.
        var reason = restriction == CampaignChannelState.Available ? null : control?.ReasonCode;
        return new CampaignChannelStatusItem(
            channel.ToString(),
            state.ToString(),
            until,
            enabled,
            reason,
            usage.Used,
            usage.Limit,
            usage.PeriodEndUtc
        );
    }
}
