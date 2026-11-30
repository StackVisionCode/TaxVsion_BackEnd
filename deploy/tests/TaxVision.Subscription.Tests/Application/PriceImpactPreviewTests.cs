using TaxVision.Subscription.Application.Catalog.PriceChanges;
using TaxVision.Subscription.Domain.Plans;
using TaxVision.Subscription.Domain.Pricing;
using TaxVision.Subscription.Domain.Seats;
using TaxVision.Subscription.Domain.Subscriptions;
using TaxVision.Subscription.Domain.ValueObjects;
using TaxVision.Subscription.Tests.Domain;
using TaxVision.Subscription.Tests.TestDoubles;

namespace TaxVision.Subscription.Tests.Application;

// PRICE-GAP-12: antes de cambiar un precio, cuántas oficinas hay por edición y cuánto pagan hoy y con el precio nuevo.
public sealed class PriceImpactPreviewTests
{
    private static readonly DateTime Now = new(2026, 11, 29, 12, 0, 0, DateTimeKind.Utc);

    [Fact]
    public async Task Seat_offices_are_grouped_by_edition_and_cycle_with_current_and_new_amounts()
    {
        var pricing = SeatPricing.Seed(Guid.NewGuid(), Now);
        pricing.ReviseTypePrices(SeatType.Standard, Usd(12m), Usd(120m), "Initial", Guid.Empty, Now);
        var holdings = new FakePriceHoldingsAcrossTenants();
        var office = Guid.NewGuid();
        holdings.Seats.Add(
            PricedHoldings.Seat(pricing, SeatType.Standard, BillingCycle.Monthly, Now, Now.AddMonths(1), office)
        );
        holdings.Seats.Add(
            PricedHoldings.Seat(pricing, SeatType.Standard, BillingCycle.Monthly, Now, Now.AddMonths(1), office)
        );
        holdings.Seats.Add(PricedHoldings.Seat(pricing, SeatType.Standard, BillingCycle.Yearly, Now, Now.AddYears(1)));

        var preview = await Preview(
            new PreviewPriceImpactQuery(PriceConceptKind.Seat, "Standard", 20m, 200m),
            pricing: pricing,
            holdings: holdings
        );

        Assert.True(preview.IsSuccess, preview.IsFailure ? preview.Error.Code : null);
        Assert.Equal(2, preview.Value.TotalOffices);
        Assert.False(preview.Value.SamePrice);
        var monthly = preview.Value.Editions.Single(group => group.Cycle == "Monthly");
        Assert.Equal(
            (1, 1, 2, 2_400L, 4_000L),
            (monthly.EditionVersion, monthly.Offices, monthly.Units, monthly.CurrentAmountCents, monthly.NewAmountCents)
        );
        var yearly = preview.Value.Editions.Single(group => group.Cycle == "Yearly");
        Assert.Equal((1, 12_000L, 20_000L), (yearly.Offices, yearly.CurrentAmountCents, yearly.NewAmountCents));
    }

    [Fact]
    public async Task Add_on_offices_are_priced_by_their_quantity()
    {
        var definition = AddOnPriceEditionTests.Published(
            (BillingCycle.Monthly, 1, null, 10m),
            (BillingCycle.Yearly, 1, null, 100m)
        );
        var holdings = new FakePriceHoldingsAcrossTenants();
        holdings.AddOns.Add(PricedHoldings.AddOn(definition, 10m, BillingCycle.Monthly, Now, quantity: 3));

        var preview = await Preview(
            new PreviewPriceImpactQuery(PriceConceptKind.AddOn, definition.Id.ToString(), 15m, 150m),
            definition: definition,
            holdings: holdings
        );

        Assert.True(preview.IsSuccess, preview.IsFailure ? preview.Error.Code : null);
        var group = Assert.Single(preview.Value.Editions);
        Assert.Equal(
            (1, 3, 3_000L, 4_500L),
            (group.Offices, group.Units, group.CurrentAmountCents, group.NewAmountCents)
        );
    }

    [Fact]
    public async Task Plan_offices_are_grouped_by_the_edition_they_pay()
    {
        var plan = SubscriptionPlan
            .Create(PlanCode.Create("pro").Value, "Pro", "Pro plan", PlanTier.Pro, Guid.Empty, Now)
            .Value;
        var version = SubscriptionPlanVersion.Create(plan.Id, 1, 14, [BillingCycle.Monthly]).Value;
        PlanTestData.EnsurePublishableFeature(version);
        version.AddPriceTier(PlanPriceTier.Create(version.Id, BillingCycle.Monthly, 1, null, Usd(49m)).Value);
        plan.AddVersion(version, Guid.Empty, Now);
        plan.PublishVersion(version.Id, Now, Guid.Empty, Now);
        var subscribers = new InMemoryPlanSubscriptions(Office(plan, version), Office(plan, version));

        var preview = await Preview(
            new PreviewPriceImpactQuery(PriceConceptKind.Plan, plan.Id.ToString(), 59m, 590m),
            plan: plan,
            subscribers: subscribers
        );

        Assert.True(preview.IsSuccess, preview.IsFailure ? preview.Error.Code : null);
        var group = Assert.Single(preview.Value.Editions);
        Assert.Equal(
            (1, 2, 9_800L, 11_800L),
            (group.EditionVersion, group.Offices, group.CurrentAmountCents, group.NewAmountCents)
        );
    }

    private static TenantSubscription Office(SubscriptionPlan plan, SubscriptionPlanVersion version) =>
        TenantSubscription
            .ActivateImmediately(
                Guid.NewGuid(),
                plan,
                version,
                BillingCycle.Monthly,
                Now,
                Now.AddMonths(1),
                Guid.Empty,
                Now
            )
            .Value;

    private static Task<BuildingBlocks.Results.Result<PriceImpactPreview>> Preview(
        PreviewPriceImpactQuery query,
        SubscriptionPlan? plan = null,
        TaxVision.Subscription.Domain.AddOns.AddOnDefinition? definition = null,
        SeatPricing? pricing = null,
        FakePriceHoldingsAcrossTenants? holdings = null,
        InMemoryPlanSubscriptions? subscribers = null
    ) =>
        PreviewPriceImpactHandler.Handle(
            query,
            plan is null ? new InMemoryPlanRepo() : new InMemoryPlanRepo(plan),
            definition is null ? new FakeAddOnDefinitionRepository() : new FakeAddOnDefinitionRepository(definition),
            new FakeSeatPricingRepository(pricing),
            subscribers ?? new InMemoryPlanSubscriptions(),
            holdings ?? new FakePriceHoldingsAcrossTenants(),
            default
        );

    private static Money Usd(decimal amount) => Money.Create(amount, "USD").Value;
}
