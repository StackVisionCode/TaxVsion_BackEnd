namespace TaxVision.Campaigns.Application.ChannelControl;

/// <summary><c>GET /campaigns/channels/status</c>: estado de Push e In-App para la oficina (la cuota llega con PB2).</summary>
public sealed record CampaignChannelStatusResponse(IReadOnlyList<CampaignChannelStatusItem> Channels);

/// <summary>Un canal: estado vigente y, si es temporal, hasta cuándo.</summary>
public sealed record CampaignChannelStatusItem(string Channel, string State, DateTime? BlockedUntilUtc);
