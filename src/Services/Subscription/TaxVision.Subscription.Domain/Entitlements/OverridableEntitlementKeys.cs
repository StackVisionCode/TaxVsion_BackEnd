using BuildingBlocks.Entitlements;
using BuildingBlocks.Results;
using TaxVision.Subscription.Domain.Catalog;
using TaxVision.Subscription.Domain.ValueObjects;

namespace TaxVision.Subscription.Domain.Entitlements;

/// <summary>
/// Qué claves admiten una excepción por oficina y de qué tipo es cada una. El tipo NO lo elige quien da la
/// excepción: sale del mismo catálogo que usan los planes, así una excepción nunca puede convertir un
/// número en texto y romper a los consumidores (CloudStorage, Auth, Communication).
/// <list type="bullet">
/// <item>Las del registro tipado (<see cref="EntitlementKeyRegistry"/>) que admiten excepción: comerciales y de
/// plataforma.</item>
/// <item>Módulos vendibles: <c>module.{código}</c> como Bool. Los de núcleo no: siempre están encendidos.</item>
/// </list>
/// </summary>
public static class OverridableEntitlementKeys
{
    public static Result<(EntitlementKey Key, EntitlementValueType ValueType)> Resolve(
        string key,
        IReadOnlyCollection<Module> moduleCatalog
    )
    {
        var parsed = EntitlementKey.Create(key?.Trim() ?? string.Empty);
        if (parsed.IsFailure)
            return NotOverridable(key);

        var value = parsed.Value.Value;
        if (EntitlementKeyRegistry.Find(value) is { OverrideRule: EntitlementOverrideRule.Replace } descriptor)
            return Found(parsed.Value, ToValueType(descriptor.ValueType));

        if (EntitlementKeyRegistry.IsModuleKey(value))
        {
            var code = value[EntitlementKeyRegistry.ModulePrefix.Length..];
            var module = moduleCatalog.FirstOrDefault(m =>
                string.Equals(m.Code, code, StringComparison.OrdinalIgnoreCase)
            );
            if (module is { Category: ModuleCategory.Commercial })
                return Found(parsed.Value, EntitlementValueType.Bool);
        }

        return NotOverridable(key);
    }

    private static EntitlementValueType ToValueType(EntitlementDataType dataType) =>
        dataType switch
        {
            EntitlementDataType.Bool => EntitlementValueType.Bool,
            EntitlementDataType.Int => EntitlementValueType.Int,
            EntitlementDataType.Long => EntitlementValueType.Long,
            EntitlementDataType.Decimal => EntitlementValueType.Decimal,
            _ => EntitlementValueType.String,
        };

    private static Result<(EntitlementKey Key, EntitlementValueType ValueType)> Found(
        EntitlementKey key,
        EntitlementValueType valueType
    ) => Result.Success((key, valueType));

    private static Result<(EntitlementKey Key, EntitlementValueType ValueType)> NotOverridable(string? key) =>
        Result.Failure<(EntitlementKey Key, EntitlementValueType ValueType)>(
            new Error(
                "EntitlementOverride.KeyNotOverridable",
                $"'{key}' is not a limit that can be set per office (unknown key or core module)."
            )
        );
}
