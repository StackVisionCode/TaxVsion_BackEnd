using BuildingBlocks.Messaging.PlatformIntegrationEvents;

namespace TaxVision.Subscription.Application.AddOns.Commands.CreateQuotaAddOn;

/// <summary>
/// CAT-F3.5 / Inv. 08 F2 — el PlatformAdmin da de alta un add-on de cuota sobre CUALQUIER clave vendible del registro
/// (<c>storage.max_bytes</c>, <c>communication.max_monthly_minutes</c>, <c>clients.max_portal_accounts</c>…). La clave,
/// su tipo y su regla se validan contra el registro (si no vienen, se toman de ahí). Nace en borrador: se vende al
/// publicarlo. Yearly va aparte en el request — no se asume 10×Monthly.
/// </summary>
public sealed record CreateQuotaAddOnCommand(
    string Code,
    string Name,
    string Description,
    string EntitlementKey,
    string? ValueType,
    string EntitlementAmount,
    string? MergeStrategy,
    string? MutexGroup,
    decimal MonthlyUsd,
    decimal YearlyUsd,
    Guid ActorUserId,
    bool AllowMultipleInstances = false,
    int? MaxQuantityPerPurchase = null,
    IReadOnlyList<string>? PrerequisitesAllOf = null,
    IReadOnlyList<string>? PrerequisitesAnyOf = null,
    string? DisplayCategory = null,
    int SortOrder = 0,
    string? EsName = null,
    string? EsDescription = null,
    PlatformOperatorStamp? Operator = null
);
