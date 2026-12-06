using BuildingBlocks.Common;
using TaxVision.Subscription.Application.Abstractions;
using TaxVision.Subscription.Application.Admin.Queries;
using TaxVision.Subscription.Tests.TestDoubles;

namespace TaxVision.Subscription.Tests.Application;

/// <summary>V2-F6-L07: listados comerciales de plataforma con tope de 100 por página y total.</summary>
public sealed class ListSubscriberMigrationsQueryTests
{
    [Fact]
    public async Task Caps_page_size_and_returns_total()
    {
        var reader = new FakeCommercialListingReader();
        var planId = Guid.NewGuid();

        var result = await ListSubscriberMigrationsHandler.Handle(
            new ListSubscriberMigrationsQuery(planId, Page: 2, PageSize: 500),
            reader,
            CancellationToken.None
        );

        CommercialListingAssert.Capped(result.Value, reader, expectedPage: 2);
        Assert.Equal(planId, reader.LastPlanId);
    }
}

public sealed class ListPriceMigrationsQueryTests
{
    [Fact]
    public async Task Caps_page_size_and_returns_total()
    {
        var reader = new FakeCommercialListingReader();

        var result = await ListPriceMigrationsHandler.Handle(
            new ListPriceMigrationsQuery(Page: 0, PageSize: 1000),
            reader,
            CancellationToken.None
        );

        CommercialListingAssert.Capped(result.Value, reader, expectedPage: 1);
    }
}

public sealed class ListAppliedCatalogRevisionsQueryTests
{
    [Fact]
    public async Task Caps_page_size_and_returns_total()
    {
        var reader = new FakeCommercialListingReader();

        var result = await ListAppliedCatalogRevisionsHandler.Handle(
            new ListAppliedCatalogRevisionsQuery(Page: 1, PageSize: 101),
            reader,
            CancellationToken.None
        );

        CommercialListingAssert.Capped(result.Value, reader, expectedPage: 1);
    }
}

public sealed class SearchEntitlementOverridesQueryTests
{
    [Fact]
    public async Task Caps_page_size_and_returns_total()
    {
        var reader = new FakeCommercialListingReader();
        var bus = new CapturingMessageBus();
        var tenantId = Guid.NewGuid();
        var before = new DateTime(2027, 1, 1, 0, 0, 0, DateTimeKind.Utc);

        var result = await SearchEntitlementOverridesHandler.Handle(
            new SearchEntitlementOverridesQuery(
                before,
                " storage.max_gb ",
                tenantId,
                Page: 1,
                PageSize: 300,
                Operator: OperatorStamps.Operator
            ),
            reader,
            new FakeUnitOfWork(),
            bus,
            CancellationToken.None
        );

        CommercialListingAssert.Capped(result.Value, reader, expectedPage: 1);
        Assert.Equal(new EntitlementOverrideFilter(before, "storage.max_gb", tenantId), reader.LastOverrideFilter);
        // Lectura sensible de varias oficinas: queda en la auditoría del operador.
        Assert.True(OperatorStamps.SingleAudit(bus.Published).IsSensitiveRead);
    }
}

public sealed class ListActiveDiscountsQueryTests
{
    [Fact]
    public async Task Caps_page_size_and_returns_total()
    {
        var reader = new FakeCommercialListingReader();

        var result = await ListActiveDiscountsHandler.Handle(
            new ListActiveDiscountsQuery(Page: 3, PageSize: 250),
            reader,
            CancellationToken.None
        );

        CommercialListingAssert.Capped(result.Value, reader, expectedPage: 3);
    }
}

public sealed class GetAddOnDefinitionAdminQueryTests
{
    [Fact]
    public async Task Returns_the_add_on_with_its_active_purchases()
    {
        var definition = AddOnTestCatalog.QuotaAddOn("storage_pack");
        var reader = new FakeCommercialListingReader { ActivePurchases = 7 };

        var result = await GetAddOnDefinitionAdminHandler.Handle(
            new GetAddOnDefinitionAdminQuery(definition.Id),
            new FakeAddOnDefinitionRepository(definition),
            new FakeModuleRepo(),
            reader,
            CancellationToken.None
        );

        Assert.Equal(
            (definition.Id, "storage_pack", 7),
            (result.Value.Definition.Id, result.Value.Definition.Code, result.Value.ActivePurchases)
        );
    }

    [Fact]
    public async Task Unknown_add_on_is_not_found()
    {
        var result = await GetAddOnDefinitionAdminHandler.Handle(
            new GetAddOnDefinitionAdminQuery(Guid.NewGuid()),
            new FakeAddOnDefinitionRepository(),
            new FakeModuleRepo(),
            new FakeCommercialListingReader(),
            CancellationToken.None
        );

        Assert.Equal("AddOn.NotFound", result.Error.Code);
    }
}

internal static class CommercialListingAssert
{
    public static void Capped<T>(PagedResult<T> page, FakeCommercialListingReader reader, int expectedPage)
    {
        Assert.Equal(AdminPaging.MaxPageSize, reader.LastPageSize);
        Assert.Equal(expectedPage, reader.LastPage);
        Assert.Equal(AdminPaging.MaxPageSize, page.Size);
        Assert.Equal(FakeCommercialListingReader.Total, page.TotalCount);
    }
}

/// <summary>Lector falso: anota la página pedida y devuelve un total fijo.</summary>
internal sealed class FakeCommercialListingReader : ICommercialListingReader
{
    public const int Total = 345;

    public int LastPage { get; private set; }
    public int LastPageSize { get; private set; }
    public Guid? LastPlanId { get; private set; }
    public EntitlementOverrideFilter? LastOverrideFilter { get; private set; }
    public int ActivePurchases { get; init; }

    public Task<(
        IReadOnlyList<SubscriberMigrationSummaryResponse> Items,
        int TotalCount
    )> ListSubscriberMigrationsAsync(Guid planId, int page, int pageSize, CancellationToken ct = default)
    {
        LastPlanId = planId;
        return Empty<SubscriberMigrationSummaryResponse>(page, pageSize);
    }

    public Task<(IReadOnlyList<PriceMigrationSummaryResponse> Items, int TotalCount)> ListPriceMigrationsAsync(
        int page,
        int pageSize,
        CancellationToken ct = default
    ) => Empty<PriceMigrationSummaryResponse>(page, pageSize);

    public Task<(IReadOnlyList<AppliedCatalogRevisionResponse> Items, int TotalCount)> ListCatalogRevisionsAsync(
        int page,
        int pageSize,
        CancellationToken ct = default
    ) => Empty<AppliedCatalogRevisionResponse>(page, pageSize);

    public Task<(IReadOnlyList<EntitlementOverrideAdminResponse> Items, int TotalCount)> SearchOverridesAsync(
        EntitlementOverrideFilter filter,
        int page,
        int pageSize,
        CancellationToken ct = default
    )
    {
        LastOverrideFilter = filter;
        return Empty<EntitlementOverrideAdminResponse>(page, pageSize);
    }

    public Task<(IReadOnlyList<ActiveDiscountAdminResponse> Items, int TotalCount)> ListActiveDiscountsAsync(
        DateTime nowUtc,
        int page,
        int pageSize,
        CancellationToken ct = default
    ) => Empty<ActiveDiscountAdminResponse>(page, pageSize);

    public Task<int> CountActiveAddOnPurchasesAsync(Guid addOnDefinitionId, CancellationToken ct = default) =>
        Task.FromResult(ActivePurchases);

    private Task<(IReadOnlyList<T> Items, int TotalCount)> Empty<T>(int page, int pageSize)
    {
        LastPage = page;
        LastPageSize = pageSize;
        return Task.FromResult<(IReadOnlyList<T>, int)>(([], Total));
    }
}
