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
}
