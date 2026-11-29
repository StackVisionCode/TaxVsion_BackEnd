using BuildingBlocks.Results;
using TaxVision.Campaigns.Application.ChannelControl.Abstractions;
using TaxVision.Campaigns.Domain.Campaigns;
using TaxVision.Campaigns.Domain.ChannelControl;
using TaxVision.Campaigns.Domain.FreeChannels;

namespace TaxVision.Campaigns.Application.ChannelControl.Queries;

/// <summary>PlatformAdmin: estado e historial del canal de una oficina.</summary>
public sealed record GetCampaignChannelControlQuery(Guid TenantId, CampaignChannel Channel);

public static class GetCampaignChannelControlHandler
{
    public static async Task<Result<CampaignChannelControlResponse>> Handle(
        GetCampaignChannelControlQuery query,
        ICampaignChannelControlRepository controls,
        TimeProvider clock,
        CancellationToken ct
    )
    {
        if (!FreeCampaignChannels.IsFree(query.Channel))
            return Result.Failure<CampaignChannelControlResponse>(CampaignChannelControlErrors.ChannelNotControlled);

        var control = await controls.GetWithHistoryAsync(query.TenantId, query.Channel, ct);
        return Result.Success(
            control is null
                ? CampaignChannelControlResponse.NeverRestricted(query.TenantId, query.Channel)
                : CampaignChannelControlResponse.From(control, clock.GetUtcNow().UtcDateTime)
        );
    }
}
