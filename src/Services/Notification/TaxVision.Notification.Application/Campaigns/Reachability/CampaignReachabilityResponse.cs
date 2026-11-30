namespace TaxVision.Notification.Application.Campaigns.Reachability;

/// <summary>Respuesta de <c>POST internal/notifications/campaign-reachability</c>: un elemento por cliente pedido.</summary>
public sealed record CampaignReachabilityResponse(IReadOnlyList<CustomerReachability> Customers);
