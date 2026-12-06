using BuildingBlocks.Messaging.PlatformIntegrationEvents;

namespace TaxVision.Subscription.Application.AddOns.Commands.UpdateAddOnDraft;

/// <summary>
/// Inv. 08 F2: el PlatformAdmin ajusta un add-on en borrador: cuánto concede, compra múltiple, tope por compra, grupo
/// excluyente, requisitos, grupo visible y orden. Reemplaza todo (PUT). Lo que concede uno publicado no cambia (D3).
/// </summary>
public sealed record UpdateAddOnDraftCommand(
    Guid AddOnDefinitionId,
    bool AllowMultipleInstances,
    int? MaxQuantityPerPurchase,
    string? MutexGroup,
    IReadOnlyList<string>? PrerequisitesAllOf,
    IReadOnlyList<string>? PrerequisitesAnyOf,
    string? DisplayCategory,
    int SortOrder,
    string? GrantKey,
    string? GrantAmount,
    Guid ActorUserId,
    PlatformOperatorStamp? Operator = null
);
