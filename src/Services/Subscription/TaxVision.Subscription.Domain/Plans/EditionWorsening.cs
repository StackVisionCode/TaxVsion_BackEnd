using BuildingBlocks.Entitlements;

namespace TaxVision.Subscription.Domain.Plans;

/// <summary>
/// PW-03 (D-20): qué empeora para una oficina si pasa de una edición a otra del mismo plan. Una función o un módulo
/// que se apaga, un límite que baja, un ilimitado que pasa a tener tope o una clave nueva con tope (antes regía el
/// valor de plataforma, que puede ser mayor). Ante la duda cuenta como peor: eso solo obliga a avisar antes.
/// </summary>
public static class EditionWorsening
{
    public static IReadOnlyList<string> Of(SubscriptionPlanVersion from, SubscriptionPlanVersion to)
    {
        var worse = new List<string>();

        var toFeatures = to.Features.ToDictionary(
            f => f.FeatureKey.Value,
            f => f.DefaultEnabled,
            StringComparer.Ordinal
        );
        foreach (var feature in from.Features.Where(f => f.DefaultEnabled))
            if (!toFeatures.TryGetValue(feature.FeatureKey.Value, out var enabled) || !enabled)
                worse.Add(feature.FeatureKey.Value);

        var before = from.Entitlements.ToDictionary(e => e.Key.Value, e => e.DefaultValue, StringComparer.Ordinal);
        var after = to.Entitlements.ToDictionary(e => e.Key.Value, e => e.DefaultValue, StringComparer.Ordinal);
        foreach (var key in before.Keys.Union(after.Keys, StringComparer.Ordinal))
        {
            var was = Parse(before.GetValueOrDefault(key));
            var now = Parse(after.GetValueOrDefault(key));
            if (was is not null && now is not null && IsWorse(was, now))
                worse.Add(key);
        }

        return worse.Order(StringComparer.Ordinal).ToArray();
    }

    private static EntitlementValue? Parse(string? raw)
    {
        var parsed = EntitlementValue.Parse(raw);
        return parsed.IsSuccess ? parsed.Value : null;
    }

    private static bool IsWorse(EntitlementValue was, EntitlementValue now) =>
        was.State switch
        {
            EntitlementValueState.Disabled => false,
            EntitlementValueState.Unlimited => now.State != EntitlementValueState.Unlimited,
            EntitlementValueState.Enabled => now.State
                is not (EntitlementValueState.Enabled or EntitlementValueState.Unlimited),
            EntitlementValueState.Limited => now.State switch
            {
                EntitlementValueState.Limited => now.Limit < was.Limit,
                EntitlementValueState.Unlimited or EntitlementValueState.Enabled => false,
                _ => true,
            },
            // Sin valor (rige el de plataforma): peor si ahora se apaga o tiene tope.
            _ => now.State is EntitlementValueState.Disabled or EntitlementValueState.Limited,
        };
}
