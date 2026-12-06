using TaxVision.Subscription.Application.AddOns;
using TaxVision.Subscription.Domain.AddOns;
using TaxVision.Subscription.Domain.ValueObjects;
using TaxVision.Subscription.Tests.TestDoubles;

namespace TaxVision.Subscription.Tests.Application;

/// <summary>Una renovación que no cubre un período entero de la base (add-on reanudado tras una pausa) se prorratea.</summary>
public sealed class AddOnRenewalPricingTests
{
    private static readonly DateTime BaseStart = new(2027, 1, 1, 0, 0, 0, DateTimeKind.Utc);
    private static readonly DateTime BaseEnd = BaseStart.AddDays(30);

    [Fact]
    public void A_co_termed_renewal_charges_the_full_price()
    {
        var subscription = TestSubscriptions.Active(Guid.NewGuid(), BaseStart, BaseEnd);
        var addOn = AddOnEndingAt(subscription.TenantId, BaseStart);

        var cents = AddOnRenewalPricing.GrossCents(addOn, subscription, BaseEnd);

        Assert.Equal(3000, cents);
    }

    [Fact]
    public void A_renewal_that_covers_part_of_the_base_period_charges_that_part()
    {
        var subscription = TestSubscriptions.Active(Guid.NewGuid(), BaseStart, BaseEnd);
        var addOn = AddOnEndingAt(subscription.TenantId, BaseStart.AddDays(20));

        var cents = AddOnRenewalPricing.GrossCents(addOn, subscription, BaseEnd);

        Assert.Equal(1000, cents);
    }

    [Fact]
    public void A_renewal_past_the_base_period_charges_a_full_cycle()
    {
        var subscription = TestSubscriptions.Active(Guid.NewGuid(), BaseStart, BaseEnd);
        var addOn = AddOnEndingAt(subscription.TenantId, BaseEnd.AddDays(5));

        var cents = AddOnRenewalPricing.GrossCents(addOn, subscription, BaseEnd.AddDays(5).AddMonths(1));

        Assert.Equal(3000, cents);
    }

    private static TenantAddOn AddOnEndingAt(Guid tenantId, DateTime endUtc)
    {
        var definition = AddOnDefinition
            .Create(
                AddOnCode.Create("addon.access.crm_mobile").Value,
                "CRM mobile app",
                "desc",
                "feature",
                allowMultipleInstances: true,
                [BillingCycle.Monthly],
                Guid.Empty,
                BaseStart
            )
            .Value;
        var addOn = TenantAddOn
            .Purchase(
                tenantId,
                definition,
                quantity: 2,
                Money.Create(15m, "USD").Value,
                BillingCycle.Monthly,
                autoRenew: true,
                Guid.Empty,
                BaseStart.AddDays(-40)
            )
            .Value;
        addOn.CoTermTo(endUtc, Guid.Empty, BaseStart);
        return addOn;
    }
}
