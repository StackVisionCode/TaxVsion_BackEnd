using BuildingBlocks.Results;

namespace TaxVision.Subscription.Application.Entitlements.Queries;

/// <summary>Lista acotada (1–500) de excepciones que nunca vencen.</summary>
public static class GetOverridesWithoutExpiryHandler
{
    private const int MaxTake = 500;

    public static async Task<Result<IReadOnlyList<OverrideWithoutExpiryResponse>>> Handle(
        GetOverridesWithoutExpiryQuery query,
        IEntitlementOverridesAcrossTenants overrides,
        CancellationToken ct
    )
    {
        var take = Math.Clamp(query.Take, 1, MaxTake);
        var items = await overrides.ListWithoutExpiryAsync(take, ct);
        return Result.Success<IReadOnlyList<OverrideWithoutExpiryResponse>>(
            items
                .Select(item => new OverrideWithoutExpiryResponse(
                    item.TenantId,
                    item.Key,
                    item.ValueType.ToString(),
                    item.Value,
                    item.Reason,
                    item.CreatedBy,
                    item.CreatedAtUtc,
                    item.UpdatedAtUtc
                ))
                .ToArray()
        );
    }
}
