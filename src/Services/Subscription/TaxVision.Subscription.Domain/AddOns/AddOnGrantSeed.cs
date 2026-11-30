using TaxVision.Subscription.Domain.Entitlements;

namespace TaxVision.Subscription.Domain.AddOns;

/// <summary>Lo que concede un add-on del catálogo: una clave, su cantidad y cómo se combina.</summary>
public sealed record AddOnGrantSeed(
    string Key,
    EntitlementValueType ValueType,
    string Amount,
    AddOnMergeStrategy MergeStrategy
);
