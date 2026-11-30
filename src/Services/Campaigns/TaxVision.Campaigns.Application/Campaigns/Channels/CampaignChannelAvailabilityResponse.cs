namespace TaxVision.Campaigns.Application.Campaigns.Channels;

/// <summary>Qué canales puede elegir la oficina hoy (<c>GET /campaigns/channels/availability</c>).</summary>
public sealed record CampaignChannelAvailabilityResponse(bool Email, bool Sms, bool Push, bool InApp);
