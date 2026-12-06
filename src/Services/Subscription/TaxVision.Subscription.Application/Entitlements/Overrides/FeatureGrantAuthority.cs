using BuildingBlocks.Entitlements;
using BuildingBlocks.Results;

namespace TaxVision.Subscription.Application.Entitlements.Overrides;

/// <summary>Una feature o un módulo por excepción exige el permiso propio de conceder features.</summary>
public static class FeatureGrantAuthority
{
    public const string NotPermittedCode = "EntitlementOverride.FeatureGrantNotPermitted";

    public static Result Check(string key, bool canGrantFeatures) =>
        canGrantFeatures || !EntitlementKeyRegistry.RequiresFeatureGrant(key)
            ? Result.Success()
            : Result.Failure(
                new Error(NotPermittedCode, "Granting a feature or a module needs its own permission.").WithParams(
                    ("key", key?.Trim())
                )
            );

    public const string NotAFeatureCode = "EntitlementOverride.NotAFeature";

    /// <summary>V2-F6-L01: el endpoint de features solo acepta features y módulos; los límites van por el general.</summary>
    public static Result EnsureFeatureKey(string key) =>
        EntitlementKeyRegistry.RequiresFeatureGrant(key)
            ? Result.Success()
            : Result.Failure(
                new Error(NotAFeatureCode, "Only a feature or a module can be granted here.").WithParams(
                    ("key", key?.Trim())
                )
            );
}
