using BuildingBlocks.Entitlements;
using TaxVision.Subscription.Domain.Entitlements;
using TaxVision.Subscription.Domain.Usage;

namespace TaxVision.Subscription.Application.Usage.Queries;

/// <summary>
/// Compone cada tarjeta de consumo: límite y origen de la foto, consumo de la proyección. Un período ya cerrado sin
/// lectura nueva se muestra a cero (el período en curso aún no consumió nada).
/// </summary>
public static class MyUsageItemMapper
{
    public static IReadOnlyList<MyUsageItemResponse> Map(
        TenantEntitlementSnapshot snapshot,
        IReadOnlyList<TenantUsageSummary> summaries,
        IReadOnlyDictionary<string, UsageCommercialDetail>? commercial,
        DateTime nowUtc
    )
    {
        var entries = snapshot.Entries.ToDictionary(e => e.Key.Value, StringComparer.Ordinal);
        var latest = summaries.ToDictionary(s => s.Key, StringComparer.Ordinal);
        var items = new List<MyUsageItemResponse>();
        foreach (var descriptor in EntitlementKeyRegistry.All)
        {
            if (!IsMetered(descriptor.Kind) || !entries.TryGetValue(descriptor.Key, out var entry))
                continue;
            var detail = commercial is null ? null : commercial.GetValueOrDefault(descriptor.Key) ?? NoDetail;
            items.Add(Item(descriptor, entry, latest.GetValueOrDefault(descriptor.Key), detail, nowUtc));
        }

        return items;
    }

    private static readonly UsageCommercialDetail NoDetail = new(null, null, []);

    private static bool IsMetered(EntitlementKind kind) =>
        kind is EntitlementKind.Quota or EntitlementKind.Capacity or EntitlementKind.Concurrency;

    private static MyUsageItemResponse Item(
        EntitlementKeyDescriptor descriptor,
        EntitlementEntry entry,
        TenantUsageSummary? summary,
        UsageCommercialDetail? detail,
        DateTime nowUtc
    )
    {
        var value = ValueOf(entry);
        var current = summary is not null && summary.IsCurrentAt(nowUtc) ? summary : null;
        long? used = summary is null ? null : current?.Used ?? 0;
        long? reserved = summary is null ? null : current?.Reserved ?? 0;
        return new MyUsageItemResponse(
            descriptor.Key,
            descriptor.Kind.ToString(),
            descriptor.Unit,
            value,
            used,
            reserved,
            Remaining(value, used, reserved),
            current?.PeriodStartUtc,
            current?.PeriodEndUtc,
            entry.Source.ToString(),
            summary?.MeasuredAtUtc,
            detail is null ? null : detail.PurchasableAddOnCodes.Count > 0 && value.State == Limited,
            detail?.PurchasableAddOnCodes,
            detail?.PlanValue,
            detail?.AddOnsValue,
            detail is not null && entry.Source == EntitlementSource.Override ? entry.ExpiresAtUtc : null
        );
    }

    private const string Limited = nameof(EntitlementValueState.Limited);

    private static UsageValueResponse ValueOf(EntitlementEntry entry)
    {
        var parsed = EntitlementValue.Parse(entry.Value);
        return parsed.IsSuccess
            ? new UsageValueResponse(parsed.Value.State.ToString(), parsed.Value.Limit)
            : new UsageValueResponse(nameof(EntitlementValueState.NotConfigured), null);
    }

    private static long? Remaining(UsageValueResponse value, long? used, long? reserved) =>
        value is { State: Limited, Limit: { } limit } && used is { } u
            ? Math.Max(0, limit - u - (reserved ?? 0))
            : null;
}
