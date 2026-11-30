namespace TaxVision.Notification.Application.Campaigns.Reachability;

/// <summary>Alcanzable, o el motivo por el que no (mismos códigos que el informe del run).</summary>
public sealed record ChannelReachability(bool Reachable, string? Reason)
{
    public static ChannelReachability Yes { get; } = new(true, null);

    public static ChannelReachability No(string reason) => new(false, reason);
}
