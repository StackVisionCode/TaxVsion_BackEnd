using BuildingBlocks.Entitlements;
using BuildingBlocks.Results;
using TaxVision.Subscription.Domain.AddOns;

namespace TaxVision.Subscription.Domain.Quotas;

/// <summary>
/// D4: no se publica un add-on de un cupo que su servicio no hace cumplir. Cada clave de cuota que concede (Sum o Max,
/// no feature) debe estar en <c>Enforce</c> según la proyección; sin dato cuenta como <c>Measure</c>.
/// </summary>
public static class QuotaAddOnPublicationPolicy
{
    public const string UnknownMode = "Unknown";

    public static Result EnsureEnforced(
        AddOnDefinition definition,
        IReadOnlyDictionary<string, QuotaEnforcementState> modes
    )
    {
        foreach (var key in QuotaKeysOf(definition))
        {
            if (modes.TryGetValue(key, out var mode) && mode == QuotaEnforcementState.Enforce)
                continue;
            return Result.Failure(
                new Error(
                    "AddOn.QuotaNotEnforced",
                    "This quota is not enforced by its service yet, so its add-on cannot be published."
                ).WithParams(
                    ("key", key),
                    ("mode", modes.TryGetValue(key, out var known) ? known.ToString() : UnknownMode)
                )
            );
        }

        return Result.Success();
    }

    /// <summary>Claves de cupo que concede el add-on (las features y los módulos no tienen modo).</summary>
    public static IReadOnlyList<string> QuotaKeysOf(AddOnDefinition definition) =>
        definition
            .Entitlements.Where(entitlement =>
                entitlement.MergeStrategy is AddOnMergeStrategy.Sum or AddOnMergeStrategy.Max
                && EntitlementKeyRegistry.Find(entitlement.Key.Value)?.Kind != EntitlementKind.Feature
            )
            .Select(entitlement => entitlement.Key.Value)
            .Distinct(StringComparer.Ordinal)
            .ToList();
}
