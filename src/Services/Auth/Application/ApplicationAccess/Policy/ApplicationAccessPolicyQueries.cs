using TaxVision.Auth.Application.Abstractions;
using TaxVision.Auth.Domain.ApplicationAccess;

namespace TaxVision.Auth.Application.ApplicationAccess.Policy;

/// <summary>PlatformAdmin: modo vigente del acceso por aplicación.</summary>
public sealed record GetApplicationAccessPolicyQuery;

public static class GetApplicationAccessPolicyHandler
{
    public static async Task<ApplicationAccessPolicyResponse> Handle(
        GetApplicationAccessPolicyQuery query,
        IPlatformApplicationAccessPolicyRepository policies,
        CancellationToken ct
    )
    {
        var stored = await policies.GetAsync(ct);
        return ApplicationAccessPolicyResponse.From(
            stored ?? PlatformApplicationAccessPolicy.CreateDefault(DateTime.UtcNow),
            stored is not null
        );
    }
}

/// <summary>PlatformAdmin: últimos cambios del interruptor (tope 200).</summary>
public sealed record ListApplicationAccessPolicyChangesQuery(int Take);

public static class ListApplicationAccessPolicyChangesHandler
{
    private const int MaxTake = 200;

    public static async Task<IReadOnlyList<ApplicationAccessPolicyChangeItem>> Handle(
        ListApplicationAccessPolicyChangesQuery query,
        IPlatformApplicationAccessPolicyRepository policies,
        CancellationToken ct
    )
    {
        var changes = await policies.ListChangesAsync(Math.Clamp(query.Take, 1, MaxTake), ct);
        return changes
            .Select(c => new ApplicationAccessPolicyChangeItem(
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
