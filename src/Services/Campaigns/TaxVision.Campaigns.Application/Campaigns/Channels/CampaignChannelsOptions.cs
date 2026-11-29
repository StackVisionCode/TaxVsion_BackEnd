namespace TaxVision.Campaigns.Application.Campaigns.Channels;

/// <summary>Canales que la plataforma tiene encendidos (<c>Campaigns:Channels</c>).</summary>
public sealed class CampaignChannelsOptions
{
    public const string SectionName = "Campaigns:Channels";

    /// <summary><c>Campaigns:Channels:Push:Enabled</c>. Apagado por defecto hasta habilitarlo en producción.</summary>
    public CampaignChannelSwitch Push { get; set; } = new();

    /// <summary><c>Campaigns:Channels:InApp:Enabled</c>. Apagado por defecto hasta habilitarlo en producción.</summary>
    public CampaignChannelSwitch InApp { get; set; } = new();
}
