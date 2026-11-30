using BuildingBlocks.Results;
using TaxVision.Subscription.Domain.Catalog;
using TaxVision.Subscription.Domain.Entitlements;
using TaxVision.Subscription.Domain.Plans;

namespace TaxVision.Subscription.Application.Common;

/// <summary>
/// Valor de cada clave que da una edición, con la misma regla que la foto (edición + plataforma + módulos base), sin
/// add-ons ni excepciones. Lo usan la elegibilidad y la absorción por clave y las consecuencias del cambio de plan.
/// </summary>
public static class EditionValues
{
    public static Result<IReadOnlyDictionary<string, string>> Of(
        SubscriptionPlanVersion version,
        IReadOnlyCollection<Module> catalog
    )
    {
        var entries = ContractedEntitlementPolicy.BaseEntries(version, catalog, grantsAccess: true);
        return entries.IsFailure
            ? Result.Failure<IReadOnlyDictionary<string, string>>(entries.Error)
            : Result.Success<IReadOnlyDictionary<string, string>>(
                entries.Value.ToDictionary(pair => pair.Key, pair => pair.Value.Value, StringComparer.Ordinal)
            );
    }

    /// <summary>
    /// Lo que la oficina tiene de verdad para decidir si un add-on ya está incluido: la edición con sus excepciones
    /// vigentes encima (regla Replace, igual que la foto).
    /// </summary>
    public static IReadOnlyDictionary<string, string> WithOverrides(
        IReadOnlyDictionary<string, string> editionValues,
        IReadOnlyList<TenantEntitlementOverride> overrides,
        DateTime nowUtc
    )
    {
        var values = new Dictionary<string, string>(editionValues, StringComparer.Ordinal);
        foreach (var item in overrides)
            if (item.IsInForceAt(nowUtc))
                values[item.Key] = item.Value;
        return values;
    }

    /// <summary>Sin catálogo de módulos: sirve para las features que no son módulos (absorción en el cambio de plan).</summary>
    public static IReadOnlyDictionary<string, string> WithoutModuleCatalog(SubscriptionPlanVersion version)
    {
        var values = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var entitlement in version.Entitlements)
            values[entitlement.Key.Value] = entitlement.DefaultValue;
        foreach (var seed in EntitlementKeyCatalog.MissingFrom(version))
            values[seed.Key] = seed.DefaultValue;
        foreach (var feature in version.Features)
            values[feature.FeatureKey.Value] = feature.DefaultEnabled.ToString();
        return values;
    }
}
