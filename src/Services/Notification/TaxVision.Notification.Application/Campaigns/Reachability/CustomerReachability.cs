namespace TaxVision.Notification.Application.Campaigns.Reachability;

/// <summary>Push e In-App de un cliente.</summary>
public sealed record CustomerReachability(Guid CustomerId, ChannelReachability Push, ChannelReachability InApp);
