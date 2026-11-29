using TaxVision.Campaigns.Application.FreeChannels.Abstractions;
using TaxVision.Campaigns.Domain.FreeChannels;

namespace TaxVision.Campaigns.Application.FreeChannels;

/// <summary>PlatformAdmin: valores vigentes de la política de Push e In-App.</summary>
public sealed record GetFreeChannelPolicyQuery;

public static class GetFreeChannelPolicyHandler
{
    public static async Task<FreeChannelPolicyResponse> Handle(
        GetFreeChannelPolicyQuery query,
        IFreeChannelPolicyRepository policies,
        CancellationToken ct
    )
    {
        var stored = await policies.GetAsync(ct);
        return FreeChannelPolicyResponse.From(
            stored ?? FreeChannelPolicy.CreateDefault(DateTime.UtcNow),
            stored is not null
        );
    }
}

/// <summary>PlatformAdmin: últimos cambios de la política (tope 200).</summary>
public sealed record ListFreeChannelPolicyChangesQuery(int Take);

public static class ListFreeChannelPolicyChangesHandler
{
    private const int MaxTake = 200;

    public static async Task<IReadOnlyList<FreeChannelPolicyChangeItem>> Handle(
        ListFreeChannelPolicyChangesQuery query,
        IFreeChannelPolicyRepository policies,
        CancellationToken ct
    )
    {
        var changes = await policies.ListChangesAsync(Math.Clamp(query.Take, 1, MaxTake), ct);
        return changes
            .Select(c => new FreeChannelPolicyChangeItem(c.Setting, c.Before, c.After, c.Reason, c.ChangedBy, c.AtUtc))
            .ToList();
    }
}
