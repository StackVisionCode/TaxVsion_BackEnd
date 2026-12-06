using BuildingBlocks.Messaging.PlatformIntegrationEvents;

namespace TaxVision.Subscription.Application.Catalog.Commands.SetCatalogLabels;

/// <summary>Qué se nombra: un plan (por Id), un módulo (por código) o un add-on (por Id).</summary>
public enum CatalogLabelTarget
{
    Plan,
    Module,
    AddOn,
}

/// <summary>
/// F10 (COM-017): el PlatformAdmin fija el nombre y la descripción en inglés y en español de un plan, módulo o add-on.
/// El landing y el CRM los leen de la API, sin tocar su código.
/// </summary>
public sealed record SetCatalogLabelsCommand(
    CatalogLabelTarget Target,
    string Reference,
    string? EnName,
    string? EnDescription,
    string? EsName,
    string? EsDescription,
    Guid ActorUserId,
    PlatformOperatorStamp? Operator = null
);
