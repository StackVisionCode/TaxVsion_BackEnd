using BuildingBlocks.Results;

namespace TaxVision.Scribe.Application.EventMappings;

/// <summary>Códigos estables de escritura de mappings (03 §6.6).</summary>
public static class EventMappingErrors
{
    // SCR-002: los mappings los gestiona solo la plataforma; los de oficina no participan en el render.
    public static readonly Error TenantMappingsNotAllowed = new(
        "EventTemplateMapping.TenantMappingsNotAllowed",
        "Event mappings are managed by the platform; an office cannot create, edit or delete them."
    );
}
