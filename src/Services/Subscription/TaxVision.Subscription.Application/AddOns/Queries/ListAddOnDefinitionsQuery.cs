using BuildingBlocks.Entitlements;

namespace TaxVision.Subscription.Application.AddOns.Queries;

/// <summary>F11: todos los add-ons del catálogo, en cualquier estado, con lo que conceden. Solo PlatformAdmin.</summary>
public sealed record ListAddOnDefinitionsQuery;

public sealed record AddOnDefinitionAdminResponse(
    Guid Id,
    string Code,
    string Name,
    string Category,
    string Status,
    bool AllowMultipleInstances,
    string? MutexGroup,
    decimal? MonthlyUsd,
    decimal? YearlyUsd,
    int PriceVersion,
    IReadOnlyList<AddOnGrantResponse> Grants,
    EntitlementLabels Labels,
    int? MaxQuantityPerPurchase = null,
    string? DisplayCategory = null,
    int SortOrder = 0,
    AddOnPrerequisitesResponse? Prerequisites = null
);

/// <summary>Requisitos de un add-on: todas las de <c>AllOf</c> y al menos una de <c>AnyOf</c>.</summary>
public sealed record AddOnPrerequisitesResponse(IReadOnlyList<string> AllOf, IReadOnlyList<string> AnyOf);
