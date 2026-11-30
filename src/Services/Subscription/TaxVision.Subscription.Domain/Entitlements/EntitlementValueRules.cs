using BuildingBlocks.Entitlements;
using BuildingBlocks.Results;

namespace TaxVision.Subscription.Domain.Entitlements;

/// <summary>
/// Rango técnico de una clave al escribirla (excepción por oficina o borrador de edición), leído del registro
/// tipado. Una clave sin descriptor o un valor que no es una cantidad (texto, conjunto) no se acota aquí.
/// </summary>
public static class EntitlementValueRules
{
    /// <summary>Prefijo de los códigos de error al fijar una excepción por oficina.</summary>
    public const string OverrideCodes = "EntitlementOverride";

    /// <summary>Prefijo de los códigos de error al guardar un borrador de edición.</summary>
    public const string PlanEntitlementCodes = "PlanEntitlement";

    public static Result Check(string key, string value, string codePrefix)
    {
        var descriptor = EntitlementKeyRegistry.Find(key);
        if (descriptor is null)
            return EntitlementValue.IsUnlimitedLiteral(value) ? UnlimitedNotAllowed(key, codePrefix) : Result.Success();

        var parsed = EntitlementValue.Parse(value);
        if (parsed.IsFailure)
            return Result.Success();

        return descriptor.CheckRange(parsed.Value) switch
        {
            EntitlementRangeVerdict.ExceedsTechnicalMaximum => Result.Failure(
                new Error(
                    $"{codePrefix}.ExceedsTechnicalMaximum",
                    $"The value of '{key}' exceeds its technical maximum of {descriptor.TechnicalMax}."
                ).WithParams(("key", key), ("max", descriptor.TechnicalMax))
            ),
            EntitlementRangeVerdict.BelowTechnicalMinimum => Result.Failure(
                new Error(
                    $"{codePrefix}.BelowTechnicalMinimum",
                    $"The value of '{key}' is below its technical minimum of {descriptor.TechnicalMin}."
                ).WithParams(("key", key), ("min", descriptor.TechnicalMin))
            ),
            EntitlementRangeVerdict.UnlimitedNotAllowed => UnlimitedNotAllowed(key, codePrefix),
            _ => Result.Success(),
        };
    }

    private static Result UnlimitedNotAllowed(string key, string codePrefix) =>
        Result.Failure(
            new Error($"{codePrefix}.UnlimitedNotAllowed", $"'{key}' does not allow an unlimited value.").WithParams(
                ("key", key)
            )
        );
}
