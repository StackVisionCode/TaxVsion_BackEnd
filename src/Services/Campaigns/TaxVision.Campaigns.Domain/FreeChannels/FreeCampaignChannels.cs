using TaxVision.Campaigns.Domain.Campaigns;

namespace TaxVision.Campaigns.Domain.FreeChannels;

/// <summary>Push e In-App: gratis por envío, con límites técnicos (CMP-016) en vez de cobro.</summary>
public static class FreeCampaignChannels
{
    public const CampaignChannel All = CampaignChannel.Push | CampaignChannel.InApp;

    /// <summary>Motivo de la unidad que superó el tope por destinatario.</summary>
    public const string FrequencyCapReason = "frequency_cap";

    /// <summary>Motivo de la unidad de un canal restringido para la oficina.</summary>
    public const string ChannelBlockedReason = "channel_blocked";

    public static bool IsFree(CampaignChannel channel) => channel is CampaignChannel.Push or CampaignChannel.InApp;

    public static bool AnyIn(CampaignChannel channels) => (channels & All) != CampaignChannel.None;
}
