namespace TaxVision.Campaigns.Application.Runs;

/// <summary>Unidades de un canal con el mismo estado (<c>Failed</c>, <c>Skipped</c>, <c>Unknown</c>) y motivo.</summary>
public sealed record CampaignRunReasonCount(string State, string Reason, int Count);
