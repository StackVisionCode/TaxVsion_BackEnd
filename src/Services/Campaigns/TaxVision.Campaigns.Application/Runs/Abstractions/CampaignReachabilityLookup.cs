using TaxVision.Campaigns.Domain.Campaigns;

namespace TaxVision.Campaigns.Application.Runs.Abstractions;

/// <summary>Respuesta de Notification por cliente. <see cref="IsComplete"/> = falso si algún lote no se pudo leer.</summary>
public sealed record CampaignReachabilityLookup(
    IReadOnlyDictionary<Guid, CustomerChannelReach> Customers,
    bool IsComplete
)
{
    public static CampaignReachabilityLookup Unavailable { get; } =
        new(new Dictionary<Guid, CustomerChannelReach>(), false);

    /// <summary>Motivo de exclusión del cliente en el canal, o null si le llegaría o no se supo.</summary>
    public string? ReasonFor(Guid customerId, CampaignChannel channel) =>
        Customers.TryGetValue(customerId, out var reach)
            ? channel == CampaignChannel.Push
                ? reach.PushReason
                : reach.InAppReason
            : null;
}
