using BuildingBlocks.Results;
using TaxVision.Subscription.Domain.AddOns;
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

    /// <summary>
    /// Encima, lo que conceden los add-ons activos de la oficina con regla Or (features y módulos), igual que la foto.
    /// Solo para elegibilidad: las cuotas (Sum/Max) no se suman aquí.
    /// </summary>
    public static IReadOnlyDictionary<string, string> WithActiveAddOns(
        IReadOnlyDictionary<string, string> values,
        IReadOnlyList<TenantAddOn> owned,
        IReadOnlyCollection<AddOnDefinition> definitions
    )
    {
        var result = new Dictionary<string, string>(values, StringComparer.Ordinal);
        foreach (var addOn in owned)
        {
            if (addOn.Status != AddOnStatus.Active)
                continue;
            foreach (var definition in definitions)
                if (definition.Id == addOn.AddOnDefinitionId)
                    GrantFlags(definition, result);
        }
        return result;
    }

    private static void GrantFlags(AddOnDefinition definition, Dictionary<string, string> values)
    {
        foreach (var feature in definition.Features)
            if (feature.Enabled)
                values[feature.FeatureKey.Value] = true.ToString();
        foreach (var entitlement in definition.Entitlements)
            if (
                entitlement.MergeStrategy == AddOnMergeStrategy.Or
                && bool.TryParse(entitlement.Value, out var on)
                && on
            )
                values[entitlement.Key.Value] = true.ToString();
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
