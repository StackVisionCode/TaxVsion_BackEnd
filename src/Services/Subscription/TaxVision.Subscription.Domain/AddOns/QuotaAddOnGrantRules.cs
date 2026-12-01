using System.Globalization;
using BuildingBlocks.Entitlements;
using BuildingBlocks.Results;
using EntitlementValueType = TaxVision.Subscription.Domain.Entitlements.EntitlementValueType;

namespace TaxVision.Subscription.Domain.AddOns;

/// <summary>
/// Inv. 08 F2 (A-2): lo que concede un add-on de cuota se valida contra el registro de claves. La clave existe, no es
/// una feature, se vende (no <c>NotSold</c>) y el tipo y la regla son los del registro. Si no se indican, se toman de ahí.
/// </summary>
public static class QuotaAddOnGrantRules
{
    public static Result<AddOnGrantSeed> Resolve(string? key, string? valueType, string? mergeStrategy, string? amount)
    {
        var descriptor = EntitlementKeyRegistry.Find(key?.Trim());
        if (descriptor is null)
            return Fail(
                new Error("Entitlement.UnknownKey", "The key is not in the entitlement catalog.").WithParams(
                    ("key", key)
                )
            );
        if (descriptor.Kind == EntitlementKind.Feature)
            return Fail(
                new Error(
                    "AddOn.KeyIsAFeature",
                    "A feature is sold with a feature add-on, not a quota add-on."
                ).WithParams(("key", descriptor.Key))
            );
        if (descriptor.AddOnRule is not (EntitlementAddOnRule.Sum or EntitlementAddOnRule.Max))
            return Fail(
                new Error("AddOn.KeyIsNotSold", "This key is not sold as an add-on.").WithParams(
                    ("key", descriptor.Key)
                )
            );

        var strategy =
            descriptor.AddOnRule == EntitlementAddOnRule.Sum ? AddOnMergeStrategy.Sum : AddOnMergeStrategy.Max;
        if (!string.IsNullOrWhiteSpace(mergeStrategy) && !Matches(mergeStrategy, strategy))
            return Fail(
                new Error(
                    "AddOn.MergeStrategyMismatch",
                    "The merge strategy must be the one in the key catalog."
                ).WithParams(("key", descriptor.Key), ("expected", strategy.ToString()))
            );

        var type = Enum.Parse<EntitlementValueType>(descriptor.ValueType.ToString());
        if (!string.IsNullOrWhiteSpace(valueType) && !Matches(valueType, type))
            return Fail(
                new Error("AddOn.ValueTypeMismatch", "The value type must be the one in the key catalog.").WithParams(
                    ("key", descriptor.Key),
                    ("expected", type.ToString())
                )
            );

        var valid = ValidateAmount(descriptor, amount);
        return valid.IsFailure
            ? Fail(valid.Error)
            : Result.Success(new AddOnGrantSeed(descriptor.Key, type, valid.Value, strategy));
    }

    /// <summary>Cantidad que concede cada unidad: entera, mayor que cero y dentro del máximo técnico de la clave.</summary>
    public static Result<string> ValidateAmount(EntitlementKeyDescriptor descriptor, string? amount)
    {
        if (!long.TryParse(amount?.Trim(), NumberStyles.None, CultureInfo.InvariantCulture, out var value) || value < 1)
            return Result.Failure<string>(
                new Error("AddOn.InvalidGrantAmount", "The amount must be a whole number greater than zero.")
            );
        if (descriptor.ValueType == EntitlementDataType.Int && value > int.MaxValue)
            return Result.Failure<string>(
                new Error("AddOn.InvalidGrantAmount", "The amount is too large for this key.")
            );
        return descriptor.TechnicalMax is { } max && value > max
            ? Result.Failure<string>(
                new Error(
                    "AddOn.GrantAboveTechnicalMaximum",
                    "The amount is above the key's technical maximum."
                ).WithParams(("key", descriptor.Key), ("max", max))
            )
            : Result.Success(value.ToString(CultureInfo.InvariantCulture));
    }

    private static bool Matches<TEnum>(string raw, TEnum expected)
        where TEnum : struct, Enum =>
        Enum.TryParse<TEnum>(raw.Trim(), ignoreCase: true, out var parsed) && parsed.Equals(expected);

    private static Result<AddOnGrantSeed> Fail(Error error) => Result.Failure<AddOnGrantSeed>(error);
}
