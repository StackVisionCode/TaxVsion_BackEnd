using TaxVision.Subscription.Application.Subscriptions;
using TaxVision.Subscription.Domain.Plans;
using TaxVision.Subscription.Domain.Subscriptions;
using TaxVision.Subscription.Domain.ValueObjects;
using TaxVision.Subscription.Tests.Domain;
using TaxVision.Subscription.Tests.TestDoubles;

namespace TaxVision.Subscription.Tests.Application;

// PRICE-GAP-05: el aviso «renews in N days» cotiza con lo que se va a cobrar, también si hay un cambio agendado.
public sealed class RenewalNoticeScheduledPriceTests
{
    private static readonly DateTime Now = new(2026, 11, 29, 12, 0, 0, DateTimeKind.Utc);

    [Fact]
    public void The_notice_quotes_the_edition_scheduled_for_that_renewal()
    {
        var plan = SubscriptionPlan
            .Create(PlanCode.Create("pro").Value, "Pro", "Pro plan", PlanTier.Pro, Guid.Empty, Now)
            .Value;
        var from = Edition(plan.Id, 1, 49m);
        var to = Edition(plan.Id, 2, 59m);
        plan.AddVersion(from, Guid.Empty, Now);
        plan.PublishVersion(from.Id, Now, Guid.Empty, Now);
        plan.AddVersion(to, Guid.Empty, Now);
        plan.PublishVersion(to.Id, Now, Guid.Empty, Now);
        var office = TenantSubscription
            .ActivateImmediately(
                Guid.NewGuid(),
                plan,
                from,
                BillingCycle.Monthly,
                Now.AddDays(-23),
                Now.AddDays(7),
                Guid.Empty,
                Now
            )
            .Value;
        office.ScheduleVersionChange(plan, to.Id, office.CurrentPeriodEndUtc, Guid.NewGuid(), "price", Guid.Empty, Now);

        Assert.Equal(to.Id, RenewalNotice.PlanVersionIdForRenewal(office));
    }

    [Fact]
    public void The_notice_counts_an_add_on_at_its_scheduled_price()
    {
        var definition = AddOnPriceEditionTests.Published(
            (BillingCycle.Monthly, 1, null, 10m),
            (BillingCycle.Yearly, 1, null, 100m)
        );
        var addOn = PricedHoldings.AddOn(definition, 10m, BillingCycle.Monthly, Now.AddDays(-23), quantity: 2);
        definition.RevisePrices(Usd(15m), Usd(150m), "Repricing", Guid.Empty, Now);
        addOn.SchedulePriceChange(
            definition.ContractedPriceFor(2),
            addOn.CurrentPeriodEndUtc,
            Guid.NewGuid(),
            Guid.Empty,
            Now
        );

        var total = RenewalNotice.TotalCents(0, [addOn], [], addOn.CurrentPeriodEndUtc);

        Assert.Equal(3_000, total);
        Assert.Equal(10m, addOn.UnitPrice.Amount);
    }

    private static Money Usd(decimal amount) => Money.Create(amount, "USD").Value;

    private static SubscriptionPlanVersion Edition(Guid planId, int number, decimal monthly)
    {
        var version = SubscriptionPlanVersion.Create(planId, number, 14, [BillingCycle.Monthly]).Value;
        PlanTestData.EnsurePublishableFeature(version);
        version.AddPriceTier(PlanPriceTier.Create(version.Id, BillingCycle.Monthly, 1, null, Usd(monthly)).Value);
        return version;
    }
}
