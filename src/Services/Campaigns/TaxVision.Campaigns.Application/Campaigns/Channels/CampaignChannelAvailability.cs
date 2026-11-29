using BuildingBlocks.Results;
using Microsoft.Extensions.Options;
using TaxVision.Campaigns.Domain.Campaigns;

namespace TaxVision.Campaigns.Application.Campaigns.Channels;

/// <summary>
/// Aplica los interruptores de canal: con Push apagado no se crea, edita ni envía una campaña con Push, y los envíos
/// agendados de antes salen sin unidades Push.
/// </summary>
public sealed class CampaignChannelAvailability(IOptions<CampaignChannelsOptions> options)
{
    public bool IsAvailable(CampaignChannel channel) => channel != CampaignChannel.Push || options.Value.Push.Enabled;

    /// <summary>Falla con <c>Campaign.Channel.Disabled</c> si algún canal elegido está apagado.</summary>
    public Result EnsureAvailable(CampaignChannel channels) =>
        channels.HasFlag(CampaignChannel.Push) && !IsAvailable(CampaignChannel.Push)
            ? Result.Failure(CampaignErrors.ChannelDisabled(CampaignChannel.Push))
            : Result.Success();

    /// <summary>Los canales elegidos que hoy se pueden usar.</summary>
    public CampaignChannel Usable(CampaignChannel channels) =>
        IsAvailable(CampaignChannel.Push) ? channels : channels & ~CampaignChannel.Push;

    public CampaignChannelAvailabilityResponse Describe() => new(true, true, IsAvailable(CampaignChannel.Push));
}
