using TaxVision.Signature.Domain.Quota;

namespace TaxVision.Signature.Application.Quota.Policy;

/// <summary>PlatformAdmin: modo vigente de la cuota de firmas.</summary>
public sealed record GetSignatureQuotaPolicyQuery;

public static class GetSignatureQuotaPolicyHandler
{
    public static async Task<SignatureQuotaPolicyResponse> Handle(
        GetSignatureQuotaPolicyQuery query,
        ISignatureQuotaPolicyRepository policies,
        CancellationToken ct
    )
    {
        var stored = await policies.GetAsync(ct);
        return SignatureQuotaPolicyResponse.From(
            stored ?? SignatureQuotaPolicy.CreateDefault(DateTime.UtcNow),
            stored is not null
        );
    }
}

/// <summary>PlatformAdmin: últimos cambios de la política (tope 200).</summary>
public sealed record ListSignatureQuotaPolicyChangesQuery(int Take);

public static class ListSignatureQuotaPolicyChangesHandler
{
    private const int MaxTake = 200;

    public static async Task<IReadOnlyList<SignatureQuotaPolicyChangeItem>> Handle(
        ListSignatureQuotaPolicyChangesQuery query,
        ISignatureQuotaPolicyRepository policies,
        CancellationToken ct
    )
    {
        var changes = await policies.ListChangesAsync(Math.Clamp(query.Take, 1, MaxTake), ct);
        return changes
            .Select(c => new SignatureQuotaPolicyChangeItem(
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
