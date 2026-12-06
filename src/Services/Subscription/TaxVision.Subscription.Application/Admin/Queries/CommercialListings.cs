using BuildingBlocks.Common;
using BuildingBlocks.Messaging.PlatformIntegrationEvents;
using BuildingBlocks.Persistence;
using BuildingBlocks.Results;
using TaxVision.Subscription.Application.Abstractions;
using TaxVision.Subscription.Application.AddOns.Queries;
using TaxVision.Subscription.Application.Platform;
using Wolverine;

namespace TaxVision.Subscription.Application.Admin.Queries;

/// <summary>Página de los listados de plataforma: mínimo 1, tamaño entre 1 y 100.</summary>
public static class AdminPaging
{
    public const int MaxPageSize = 100;
    public const int DefaultPageSize = 20;

    public static (int Page, int PageSize) Normalize(int page, int pageSize) =>
        (page < 1 ? 1 : page, pageSize < 1 ? DefaultPageSize : Math.Min(pageSize, MaxPageSize));
}

// V2-F6-L07: listados comerciales. Solo lectura; tope de 100 por página y total.

public sealed record ListSubscriberMigrationsQuery(Guid PlanId, int Page = 1, int PageSize = 20);

public sealed record SubscriberMigrationSummaryResponse(
    Guid Id,
    Guid PlanId,
    string PlanCode,
    int ToEdition,
    string Mode,
    int NoticeDays,
    string Reason,
    string Status,
    int Offices,
    DateTime CreatedAtUtc,
    DateTime? CompletedAtUtc,
    DateTime? CancelledAtUtc
);

public sealed record ListPriceMigrationsQuery(int Page = 1, int PageSize = 20);

public sealed record PriceMigrationSummaryResponse(
    Guid Id,
    string ConceptKind,
    string ConceptCode,
    string ConceptName,
    int ToEditionVersion,
    int NoticeDays,
    string Reason,
    string Status,
    int Offices,
    DateTime CreatedAtUtc,
    DateTime? CompletedAtUtc,
    DateTime? CancelledAtUtc
);

public sealed record ListAppliedCatalogRevisionsQuery(int Page = 1, int PageSize = 20);

/// <summary>Una revisión del catálogo por código ya aplicada: qué hizo y cuándo salieron sus avisos.</summary>
public sealed record AppliedCatalogRevisionResponse(
    string RevisionId,
    string Summary,
    DateTime AppliedAtUtc,
    DateTime? FollowUpPublishedAtUtc
);

/// <summary>Filtros opcionales; sin ninguno lista todas las excepciones.</summary>
public sealed record EntitlementOverrideFilter(DateTime? ExpiringBeforeUtc, string? Key, Guid? TenantId);

public sealed record SearchEntitlementOverridesQuery(
    DateTime? ExpiringBeforeUtc,
    string? Key,
    Guid? TenantId,
    int Page = 1,
    int PageSize = 20,
    PlatformOperatorStamp? Operator = null
);

public sealed record EntitlementOverrideAdminResponse(
    Guid TenantId,
    string Key,
    string ValueType,
    string Value,
    string Reason,
    DateTime? ExpiresAtUtc,
    Guid GrantedBy,
    DateTime GrantedAtUtc,
    DateTime UpdatedAtUtc
);

public sealed record ListActiveDiscountsQuery(int Page = 1, int PageSize = 20);

/// <summary>Descuento vigente de una oficina. El código va enmascarado, nunca en claro.</summary>
public sealed record ActiveDiscountAdminResponse(
    Guid DiscountId,
    Guid TenantId,
    string Source,
    string? CodeDisplay,
    int? PercentBasisPoints,
    long? AmountCents,
    string? Currency,
    string Duration,
    int? Months,
    string AppliesTo,
    string? PlanCode,
    string? Reason,
    DateTime StartsAtUtc,
    DateTime? EndsAtUtc,
    Guid GrantedBy,
    DateTime GrantedAtUtc
);

public sealed record GetAddOnDefinitionAdminQuery(Guid AddOnId);

public sealed record AddOnDefinitionDetailAdminResponse(AddOnDefinitionAdminResponse Definition, int ActivePurchases);

public static class ListSubscriberMigrationsHandler
{
    public static async Task<Result<PagedResult<SubscriberMigrationSummaryResponse>>> Handle(
        ListSubscriberMigrationsQuery query,
        ICommercialListingReader reader,
        CancellationToken ct
    )
    {
        var (page, size) = AdminPaging.Normalize(query.Page, query.PageSize);
        var (items, total) = await reader.ListSubscriberMigrationsAsync(query.PlanId, page, size, ct);
        return Result.Success(new PagedResult<SubscriberMigrationSummaryResponse>(items, page, size, total));
    }
}

public static class ListPriceMigrationsHandler
{
    public static async Task<Result<PagedResult<PriceMigrationSummaryResponse>>> Handle(
        ListPriceMigrationsQuery query,
        ICommercialListingReader reader,
        CancellationToken ct
    )
    {
        var (page, size) = AdminPaging.Normalize(query.Page, query.PageSize);
        var (items, total) = await reader.ListPriceMigrationsAsync(page, size, ct);
        return Result.Success(new PagedResult<PriceMigrationSummaryResponse>(items, page, size, total));
    }
}

public static class ListAppliedCatalogRevisionsHandler
{
    public static async Task<Result<PagedResult<AppliedCatalogRevisionResponse>>> Handle(
        ListAppliedCatalogRevisionsQuery query,
        ICommercialListingReader reader,
        CancellationToken ct
    )
    {
        var (page, size) = AdminPaging.Normalize(query.Page, query.PageSize);
        var (items, total) = await reader.ListCatalogRevisionsAsync(page, size, ct);
        return Result.Success(new PagedResult<AppliedCatalogRevisionResponse>(items, page, size, total));
    }
}

public static class SearchEntitlementOverridesHandler
{
    public static async Task<Result<PagedResult<EntitlementOverrideAdminResponse>>> Handle(
        SearchEntitlementOverridesQuery query,
        ICommercialListingReader reader,
        IUnitOfWork unitOfWork,
        IMessageBus bus,
        CancellationToken ct
    )
    {
        var (page, size) = AdminPaging.Normalize(query.Page, query.PageSize);
        var filter = new EntitlementOverrideFilter(
            query.ExpiringBeforeUtc,
            string.IsNullOrWhiteSpace(query.Key) ? null : query.Key.Trim(),
            query.TenantId
        );
        var (items, total) = await reader.SearchOverridesAsync(filter, page, size, ct);

        // Lectura sensible de varias oficinas: se registra por outbox, igual que el listado sin vencimiento.
        var operatorAudit = SubscriptionOperatorAudit.Build(
            query.Operator,
            SubscriptionOperatorAudit.OverridesViewed,
            "TenantEntitlementOverride",
            "overrides-search",
            targetTenantId: filter.TenantId,
            after: new
            {
                expiringBeforeUtc = filter.ExpiringBeforeUtc,
                key = filter.Key,
                page,
                pageSize = size,
            },
            sensitiveRead: true
        );
        if (operatorAudit.IsFailure)
            return Result.Failure<PagedResult<EntitlementOverrideAdminResponse>>(operatorAudit.Error);
        if (operatorAudit.Value is not null)
        {
            await unitOfWork.SaveChangesAsync(ct);
            await bus.PublishAsync(operatorAudit.Value);
        }

        return Result.Success(new PagedResult<EntitlementOverrideAdminResponse>(items, page, size, total));
    }
}

public static class ListActiveDiscountsHandler
{
    public static async Task<Result<PagedResult<ActiveDiscountAdminResponse>>> Handle(
        ListActiveDiscountsQuery query,
        ICommercialListingReader reader,
        CancellationToken ct
    )
    {
        var (page, size) = AdminPaging.Normalize(query.Page, query.PageSize);
        var (items, total) = await reader.ListActiveDiscountsAsync(DateTime.UtcNow, page, size, ct);
        return Result.Success(new PagedResult<ActiveDiscountAdminResponse>(items, page, size, total));
    }
}

public static class GetAddOnDefinitionAdminHandler
{
    public static async Task<Result<AddOnDefinitionDetailAdminResponse>> Handle(
        GetAddOnDefinitionAdminQuery query,
        IAddOnDefinitionRepository addOnDefinitions,
        IModuleRepository modules,
        ICommercialListingReader reader,
        CancellationToken ct
    )
    {
        var definition = await addOnDefinitions.GetByIdAsync(query.AddOnId, ct);
        if (definition is null)
            return Result.Failure<AddOnDefinitionDetailAdminResponse>(new Error("AddOn.NotFound", "Add-on not found."));

        var catalog = await modules.GetAllAsync(ct);
        var purchases = await reader.CountActiveAddOnPurchasesAsync(definition.Id, ct);
        return Result.Success(
            new AddOnDefinitionDetailAdminResponse(
                ListAddOnDefinitionsHandler.ToAdminResponse(definition, catalog),
                purchases
            )
        );
    }
}
