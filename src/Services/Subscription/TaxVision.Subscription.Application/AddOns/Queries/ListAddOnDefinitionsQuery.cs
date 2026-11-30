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
    EntitlementLabels Labels
);
