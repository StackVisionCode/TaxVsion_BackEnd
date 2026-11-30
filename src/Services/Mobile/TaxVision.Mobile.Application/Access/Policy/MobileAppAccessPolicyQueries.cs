using TaxVision.Mobile.Domain.Access;

namespace TaxVision.Mobile.Application.Access.Policy;

/// <summary>PlatformAdmin: modo vigente del acceso a la app del cliente.</summary>
public sealed record GetMobileAppAccessPolicyQuery;

public static class GetMobileAppAccessPolicyHandler
{
    public static async Task<MobileAppAccessPolicyResponse> Handle(
        GetMobileAppAccessPolicyQuery query,
        IMobileAppAccessPolicyRepository policies,
        CancellationToken ct
    )
    {
        var stored = await policies.GetAsync(ct);
        return MobileAppAccessPolicyResponse.From(
            stored ?? MobileAppAccessPolicy.CreateDefault(DateTime.UtcNow),
            stored is not null
        );
    }
}

/// <summary>PlatformAdmin: últimos cambios de la política (tope 200).</summary>
public sealed record ListMobileAppAccessPolicyChangesQuery(int Take);

public static class ListMobileAppAccessPolicyChangesHandler
{
    private const int MaxTake = 200;

    public static async Task<IReadOnlyList<MobileAppAccessPolicyChangeItem>> Handle(
        ListMobileAppAccessPolicyChangesQuery query,
        IMobileAppAccessPolicyRepository policies,
        CancellationToken ct
    )
    {
        var changes = await policies.ListChangesAsync(Math.Clamp(query.Take, 1, MaxTake), ct);
        return changes
            .Select(c => new MobileAppAccessPolicyChangeItem(
                c.Setting,
                c.Before,
                c.After,
                c.Reason,
                c.ChangedBy,
                c.AtUtc
            ))
            .ToList();
    }
}
