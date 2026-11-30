using BuildingBlocks.Caching;
using BuildingBlocks.Results;
using TaxVision.Subscription.Application.Abstractions;

namespace TaxVision.Subscription.Application.Usage.Queries;

/// <summary>
/// Foto + proyección, las dos en Subscription: ninguna llamada a otro servicio. Caché corta por oficina y por nivel
/// de detalle (con y sin <c>billing.view</c> no comparten entrada).
/// </summary>
public static class GetMyUsageHandler
{
    private static readonly TimeSpan CacheTtl = TimeSpan.FromSeconds(30);

    public static async Task<Result<IReadOnlyList<MyUsageItemResponse>>> Handle(
        GetMyUsageQuery query,
        ITenantEntitlementSnapshotRepository snapshots,
        ITenantUsageSummaryRepository summaries,
        IUsageCommercialDetailReader commercial,
        ICacheService cache,
        CancellationToken ct
    )
    {
        var items = await cache.GetOrCreateAsync(
            UsageCacheKeys.MyUsage(query.TenantId, query.IncludeCommercialDetail),
            innerCt => BuildAsync(query, snapshots, summaries, commercial, innerCt),
            CacheTtl,
            ct
        );

        return items is null
            ? Result.Failure<IReadOnlyList<MyUsageItemResponse>>(
                new Error("EntitlementSnapshot.NotFound", "No entitlement snapshot exists for this tenant yet.")
            )
            : Result.Success(items);
    }

    private static async Task<IReadOnlyList<MyUsageItemResponse>?> BuildAsync(
        GetMyUsageQuery query,
        ITenantEntitlementSnapshotRepository snapshots,
        ITenantUsageSummaryRepository summaries,
        IUsageCommercialDetailReader commercial,
        CancellationToken ct
    )
    {
        var snapshot = await snapshots.GetByTenantIdAsync(query.TenantId, ct);
        if (snapshot is null)
            return null;

        var latest = await summaries.GetLatestPerKeyAsync(query.TenantId, ct);
        var detail = query.IncludeCommercialDetail ? await commercial.ReadAsync(query.TenantId, ct) : null;
        return MyUsageItemMapper.Map(snapshot, latest, detail, DateTime.UtcNow);
    }
}
