using System.Globalization;
using TaxVision.Subscription.Application.Abstractions;
using TaxVision.Subscription.Domain.Plans;

namespace TaxVision.Subscription.Application.Subscriptions;

/// <summary>
/// Almacenamiento de una oficina que baja a un plan con menos espacio: lo que usa, lo que tiene y lo que tendría. Los
/// paquetes comprados sobreviven al cambio. <see cref="UsedBytes"/> null = CloudStorage no respondió.
/// </summary>
public sealed record DowngradeStorage(long? UsedBytes, long MaxBytes, long MaxBytesAfterChange)
{
    public bool Overflows => UsedBytes > MaxBytesAfterChange;

    public PlanChangeConsequence AsConsequence() =>
        new(
            Overflows ? "over_capacity" : "limit_reduced",
            CommercialTerms.StorageMaxBytesKey,
            MaxBytes.ToString(CultureInfo.InvariantCulture),
            MaxBytesAfterChange.ToString(CultureInfo.InvariantCulture),
            UsedBytes,
            Overflows
        );

    /// <summary>Null si el espacio no baja: el plan nuevo trae igual o más, o la oficina tiene una excepción.</summary>
    public static async Task<DowngradeStorage?> MeasureAsync(
        Guid tenantId,
        SubscriptionPlanVersion current,
        SubscriptionPlanVersion target,
        ISubscriberMigrationReads offices,
        IStorageUsageClient usage,
        CancellationToken ct
    )
    {
        if (
            CommercialTerms.Of(current).StorageMaxBytes is not { } from
            || CommercialTerms.Of(target).StorageMaxBytes is not { } to
            || to >= from
        )
            return null;

        var holdings = (await offices.GetHoldingsAsync([tenantId], ct))[tenantId];
        if (holdings.OverriddenKeys.Contains(CommercialTerms.StorageMaxBytesKey))
            return null;

        var purchased = Math.Max(0, (holdings.SnapshotStorageMaxBytes ?? 0) - from);
        return new DowngradeStorage(await usage.GetUsedBytesAsync(tenantId, ct), from + purchased, to + purchased);
    }
}
