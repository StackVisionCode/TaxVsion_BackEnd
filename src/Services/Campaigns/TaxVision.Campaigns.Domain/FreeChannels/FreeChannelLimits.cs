using TaxVision.Campaigns.Domain.Campaigns;

namespace TaxVision.Campaigns.Domain.FreeChannels;

/// <summary>Foto inmutable de la política vigente: lo que aplican la apertura, el agendado y el dispatch.</summary>
public sealed record FreeChannelLimits(
    FreeChannelsMode Mode,
    FrequencyCap PushCap,
    FrequencyCap InAppCap,
    QuietHoursWindow PushQuietHours,
    MinimumRecurrence MinimumRecurrence,
    DeviceFreshness DeviceFreshness,
    bool InvalidTokenSignalEnabled
)
{
    public bool Enforces => Mode == FreeChannelsMode.Enforce;

    /// <summary>El tope del canal, o null si el canal no tiene tope.</summary>
    public FrequencyCap? CapFor(CampaignChannel channel) =>
        channel switch
        {
            CampaignChannel.Push => PushCap,
            CampaignChannel.InApp => InAppCap,
            _ => null,
        };
}
