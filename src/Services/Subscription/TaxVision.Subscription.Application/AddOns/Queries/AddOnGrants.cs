using TaxVision.Subscription.Domain.AddOns;

namespace TaxVision.Subscription.Application.AddOns.Queries;

/// <summary>Lo que concede un add-on, leído de su definición: features (módulos) y claves.</summary>
public static class AddOnGrants
{
    public static IReadOnlyList<AddOnGrantResponse> Of(AddOnDefinition definition)
    {
        var grants = new List<AddOnGrantResponse>();
        foreach (var feature in definition.Features.Where(feature => feature.Enabled))
            grants.Add(new AddOnGrantResponse(feature.FeatureKey.Value, "Bool", true.ToString(), "Or"));
        foreach (var entitlement in definition.Entitlements)
            grants.Add(
                new AddOnGrantResponse(
                    entitlement.Key.Value,
                    entitlement.ValueType.ToString(),
                    entitlement.Value,
                    entitlement.MergeStrategy.ToString()
                )
            );
        return grants;
    }
}
