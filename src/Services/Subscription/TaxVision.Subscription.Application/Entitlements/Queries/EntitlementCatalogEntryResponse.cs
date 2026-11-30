using System.Text.Json.Serialization;
using BuildingBlocks.Entitlements;

namespace TaxVision.Subscription.Application.Entitlements.Queries;

/// <summary>
/// Una clave del catálogo. Los campos técnicos (rango, reglas, dueño, modo de fallo, facturable) van solo para
/// PlatformAdmin; para el resto quedan nulos y no se serializan.
/// </summary>
public sealed record EntitlementCatalogEntryResponse(
    string Key,
    string Kind,
    string ValueType,
    string? Unit,
    string Period,
    bool AllowsUnlimited,
    EntitlementLabels Labels
)
{
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public long? TechnicalMin { get; init; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public long? TechnicalMax { get; init; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? AddOnRule { get; init; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? OverrideRule { get; init; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? OwnerContext { get; init; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? FailureMode { get; init; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public bool? Billable { get; init; }
}
