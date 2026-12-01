using BuildingBlocks.Entitlements;

namespace TaxVision.Subscription.Application.AddOns.Queries;

/// <summary>
/// Una clave que concede un add-on por unidad: cuánto y con qué regla (F9/F10). <see cref="Capability"/> (Inv. 08,
/// aditivo) trae del registro la clase, la unidad, el período y los textos en/es de la clave, para que un frontend pinte
/// cualquier add-on sin una lista fija; null en una clave fuera del registro (módulos).
/// </summary>
public sealed record AddOnGrantResponse(
    string Key,
    string ValueType,
    string Amount,
    string MergeStrategy,
    AddOnCapabilityResponse? Capability = null
);

/// <summary>Lo que el registro dice de una clave: clase (Quota, Capacity…), unidad, período y textos en/es.</summary>
public sealed record AddOnCapabilityResponse(string Kind, string? Unit, string Period, EntitlementLabels Labels)
{
    public static AddOnCapabilityResponse? Of(string key) =>
        EntitlementKeyRegistry.Find(key) is { } descriptor
            ? new AddOnCapabilityResponse(
                descriptor.Kind.ToString(),
                descriptor.Unit,
                descriptor.Period.ToString(),
                descriptor.Labels
            )
            : null;
}
