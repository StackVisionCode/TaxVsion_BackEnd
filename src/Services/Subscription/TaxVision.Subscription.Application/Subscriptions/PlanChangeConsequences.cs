using System.Globalization;
using BuildingBlocks.Entitlements;
using TaxVision.Subscription.Domain.Usage;

namespace TaxVision.Subscription.Application.Subscriptions;

/// <summary>
/// F8: qué pierde o baja la oficina al cambiar de plan, clave a clave, comparando la edición que tiene con la del plan
/// destino (las dos con la regla de la foto). Bloquea solo una capacidad que ya usa por encima del destino (p. ej.
/// buzones conectados): una cuota del mes nunca bloquea, se reinicia.
/// </summary>
public static class PlanChangeConsequences
{
    public const string ExceedsCapacityCode = "Subscription.DowngradeExceedsCapacity";

    public static IReadOnlyList<PlanChangeConsequence> Compute(
        IReadOnlyDictionary<string, string> current,
        IReadOnlyDictionary<string, string> target,
        IReadOnlyList<TenantUsageSummary> usage
    )
    {
        var used = usage.GroupBy(row => row.Key).ToDictionary(group => group.Key, group => group.First().Used);
        var consequences = new List<PlanChangeConsequence>();
        foreach (var (key, from) in current.OrderBy(pair => pair.Key, StringComparer.Ordinal))
        {
            var to = target.GetValueOrDefault(key);
            var consequence = Compare(key, from, to, used.TryGetValue(key, out var amount) ? amount : null);
            if (consequence is not null)
                consequences.Add(consequence);
        }

        return consequences;
    }

    private static PlanChangeConsequence? Compare(string key, string from, string? to, long? used)
    {
        if (IsOn(from) && !IsOn(to))
            return new PlanChangeConsequence(
                EntitlementKeyRegistry.IsModuleKey(key) ? "module_removed" : "feature_removed",
                key,
                from,
                to,
                null,
                Blocking: false
            );

        var descriptor = EntitlementKeyRegistry.Find(key);
        if (descriptor is null || !Lowers(from, to))
            return null;

        var limit = Limit(to);
        var overCapacity =
            descriptor.Kind == EntitlementKind.Capacity && used is { } amount && limit is { } max && amount > max;
        return new PlanChangeConsequence(
            overCapacity ? "over_capacity" : "limit_reduced",
            key,
            from,
            to,
            used,
            overCapacity
        );
    }

    private static bool IsOn(string? value) => bool.TryParse(value, out var flag) && flag;

    // Baja si pasa de ilimitado a un número o de un número a otro menor.
    private static bool Lowers(string from, string? to)
    {
        if (to is null || EntitlementValue.IsUnlimitedLiteral(to))
            return false;
        var target = Limit(to);
        if (target is null)
            return false;
        return EntitlementValue.IsUnlimitedLiteral(from) || (Limit(from) is { } current && target < current);
    }

    private static long? Limit(string? value) =>
        long.TryParse(value, NumberStyles.Integer, CultureInfo.InvariantCulture, out var number) ? number : null;
}
