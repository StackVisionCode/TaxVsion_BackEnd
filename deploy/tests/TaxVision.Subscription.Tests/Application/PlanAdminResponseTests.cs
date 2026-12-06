using TaxVision.Subscription.Application.Plans.Queries;
using TaxVision.Subscription.Domain.Catalog;
using TaxVision.Subscription.Domain.Plans;
using TaxVision.Subscription.Domain.ValueObjects;
using TaxVision.Subscription.Tests.TestDoubles;

namespace TaxVision.Subscription.Tests.Application;

/// <summary>V2-F6-L13: la vista de administración del plan trae si está a la venta, su rango y si es destacado.</summary>
public sealed class PlanAdminResponseTests
{
    [Fact]
    public async Task Includes_sale_flags()
    {
        var now = DateTime.UtcNow;
        var plan = CommercialCatalogFixture.Plan("growth", onSale: true);
        Assert.True(plan.SetSalesRank(SalesRank.Create(7).Value, Guid.Empty, now).IsSuccess);
        Assert.True(plan.SetFeatured(true, Guid.Empty, now).IsSuccess);

        var result = await GetPlansForAdminHandler.Handle(
            new GetPlansForAdminQuery(),
            new InMemoryPlanRepo(plan),
            CancellationToken.None
        );

        var item = Assert.Single(result.Value);
        Assert.Equal((true, 7, true), (item.IsOnSale, item.SalesRank, item.IsFeatured));
    }

    [Fact]
    public async Task Includes_the_names_shown_to_customers_in_both_languages()
    {
        var plan = CommercialCatalogFixture.Plan("growth", onSale: true);
        var labels = LocalizedLabel.Create("Growth", "For growing offices", "Crecimiento", "Para oficinas que crecen");
        Assert.True(plan.SetLabels(labels.Value, Guid.Empty, DateTime.UtcNow));

        var result = await GetPlansForAdminHandler.Handle(
            new GetPlansForAdminQuery(),
            new InMemoryPlanRepo(plan),
            CancellationToken.None
        );

        var item = Assert.Single(result.Value);
        Assert.True(item.HasCustomLabels);
        Assert.Equal(("Growth", "Crecimiento"), (item.Labels!.En.Name, item.Labels.Es.Name));
        Assert.Equal("Para oficinas que crecen", item.Labels.Es.Description);
    }

    [Fact]
    public async Task Without_own_names_it_falls_back_to_the_internal_ones_and_says_so()
    {
        var plan = CommercialCatalogFixture.Plan("growth", onSale: true);

        var result = await GetPlansForAdminHandler.Handle(
            new GetPlansForAdminQuery(),
            new InMemoryPlanRepo(plan),
            CancellationToken.None
        );

        var item = Assert.Single(result.Value);
        Assert.False(item.HasCustomLabels);
        Assert.Equal((plan.Name, plan.Name), (item.Labels!.En.Name, item.Labels.Es.Name));
    }
}
