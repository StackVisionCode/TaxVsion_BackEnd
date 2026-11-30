using BuildingBlocks.Messaging.SubscriptionIntegrationEvents;
using TaxVision.Subscription.Application.Plans.Commands.SetPlanPrices;
using TaxVision.Subscription.Domain.Plans;
using TaxVision.Subscription.Domain.ValueObjects;
using TaxVision.Subscription.Tests.TestDoubles;

namespace TaxVision.Subscription.Tests.Application;

// PRC-01 en planes: motivo obligatorio, idempotente ante el mismo precio, sin planes retirados y con correlación.
public sealed class SetPlanPricesHandlerTests
{
    private static readonly Guid Admin = Guid.NewGuid();

    [Fact]
    public async Task A_new_price_publishes_a_new_edition_and_announces_it_with_the_correlation()
    {
        var plan = Plan(monthly: 49m, yearly: 490m);
        var bus = new CapturingMessageBus();

        var result = await Handle(new SetPlanPricesCommand(plan.Id, 59m, 590m, Admin, "Repricing"), plan, bus);

        Assert.True(result.IsSuccess, result.IsFailure ? result.Error.Code : null);
        Assert.Equal(2, plan.Versions.Count);
        var changed = Assert.IsType<CatalogChangedIntegrationEvent>(Assert.Single(bus.Published));
        Assert.Equal("plan.prices", changed.ChangeKind);
        Assert.Equal("test-correlation-id", changed.CorrelationId);
    }

    [Fact]
    public async Task Requires_a_reason()
    {
        var plan = Plan(monthly: 49m, yearly: 490m);
        var unitOfWork = new FakeUnitOfWork();

        var result = await Handle(new SetPlanPricesCommand(plan.Id, 59m, 590m, Admin), plan, new(), unitOfWork);

        Assert.Equal("Catalog.ReasonRequired", result.Error.Code);
        Assert.Single(plan.Versions);
        Assert.Equal(0, unitOfWork.SaveChangesCallCount);
    }

    [Fact]
    public async Task The_same_price_publishes_no_new_edition()
    {
        var plan = Plan(monthly: 49m, yearly: 490m);
        var bus = new CapturingMessageBus();
        var unitOfWork = new FakeUnitOfWork();

        var result = await Handle(new SetPlanPricesCommand(plan.Id, 49m, 490m, Admin, "Same"), plan, bus, unitOfWork);

        Assert.True(result.IsSuccess);
        Assert.Single(plan.Versions);
        Assert.Equal(0, unitOfWork.SaveChangesCallCount);
        Assert.Empty(bus.Published);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Rejects_a_deprecated_or_archived_plan(bool archive)
    {
        var plan = Plan(monthly: 49m, yearly: 490m);
        plan.Deprecate(Admin, DateTime.UtcNow);
        if (archive)
            plan.Archive(Admin, DateTime.UtcNow);

        var result = await Handle(new SetPlanPricesCommand(plan.Id, 59m, 590m, Admin, "Repricing"), plan, new());

        Assert.Equal("Plan.PricesLocked", result.Error.Code);
        Assert.Single(plan.Versions);
    }

    // PRICE-GAP-04: los tramos por cantidad de la edición pasan a la nueva.
    [Fact]
    public async Task Quantity_tiers_are_cloned_into_the_new_edition()
    {
        var plan = Plan(monthly: 50m, yearly: 500m, volumeMonthly: 40m);

        var result = await Handle(new SetPlanPricesCommand(plan.Id, 60m, 600m, Admin, "Repricing"), plan, new());

        Assert.True(result.IsSuccess, result.IsFailure ? result.Error.Code : null);
        var published = plan.GetPublishedVersion()!;
        Assert.Equal(3, published.PriceTiers.Count);
        Assert.Contains(
            published.PriceTiers,
            tier => tier.BillingCycle == BillingCycle.Monthly && tier.MinQuantity == 10 && tier.UnitAmount.Amount == 48m
        );
    }

    private static Task<BuildingBlocks.Results.Result> Handle(
        SetPlanPricesCommand command,
        SubscriptionPlan plan,
        CapturingMessageBus bus,
        FakeUnitOfWork? unitOfWork = null
    ) =>
        SetPlanPricesHandler.Handle(
            command,
            new InMemoryPlanRepo(plan),
            unitOfWork ?? new FakeUnitOfWork(),
            new InMemoryCatalogAuditLog(),
            new FakeCorrelationContext(),
            bus,
            CancellationToken.None
        );

    private static SubscriptionPlan Plan(decimal monthly, decimal yearly, decimal? volumeMonthly = null)
    {
        var nowUtc = DateTime.UtcNow;
        var plan = SubscriptionPlan
            .Create(PlanCode.Create("pro").Value, "Pro", "Pro plan", PlanTier.Pro, Admin, nowUtc)
            .Value;
        var version = SubscriptionPlanVersion.Create(plan.Id, 1, 14, [BillingCycle.Monthly, BillingCycle.Yearly]).Value;
        PlanTestData.EnsurePublishableFeature(version);
        version.AddPriceTier(
            PlanPriceTier
                .Create(version.Id, BillingCycle.Monthly, 1, volumeMonthly is null ? null : 9, Usd(monthly))
                .Value
        );
        if (volumeMonthly is { } volume)
            version.AddPriceTier(PlanPriceTier.Create(version.Id, BillingCycle.Monthly, 10, null, Usd(volume)).Value);
        version.AddPriceTier(PlanPriceTier.Create(version.Id, BillingCycle.Yearly, 1, null, Usd(yearly)).Value);
        plan.AddVersion(version, Admin, nowUtc);
        plan.PublishVersion(version.Id, nowUtc, Admin, nowUtc);
        return plan;
    }

    private static Money Usd(decimal amount) => Money.Create(amount, "USD").Value;
}
