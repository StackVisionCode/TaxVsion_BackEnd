using TaxVision.Subscription.Domain.Metrics;
using TaxVision.Subscription.Domain.Subscriptions;
using TaxVision.Subscription.Domain.ValueObjects;

namespace TaxVision.Subscription.Tests.Domain;

/// <summary>
/// V2-F6-L08: MRR contratado = plan + add-ons por cantidad − descuentos vigentes; anual ÷ 12; sin oficinas en
/// prueba, con retención de cobro ni cerradas.
/// </summary>
public sealed class ContractedMrrCalculatorTests
{
    [Fact]
    public void Counts_quota_add_ons_by_quantity()
    {
        var office = Office(addOns: [new MrrAddOnLine(1_000, 5, BillingCycle.Monthly, "USD")]);

        var mrr = Assert.Single(ContractedMrrCalculator.Calculate([office]));

        Assert.Equal(("USD", 15_000L, 180_000L, 1), (mrr.Currency, mrr.MrrCents, mrr.ArrCents, mrr.PayingOffices));
    }

    [Fact]
    public void Excludes_billing_held_offices()
    {
        var held = Office(billingHeld: true);
        var paying = Office();

        var mrr = Assert.Single(ContractedMrrCalculator.Calculate([held, paying]));

        Assert.Equal((10_000L, 1), (mrr.MrrCents, mrr.PayingOffices));
        Assert.False(ContractedMrrCalculator.Counts(held));
    }

    [Fact]
    public void Excludes_trial_and_closed_offices()
    {
        Assert.False(ContractedMrrCalculator.Counts(Office(status: SubscriptionStatus.Trialing)));
        Assert.False(ContractedMrrCalculator.Counts(Office(closed: true)));
        Assert.False(ContractedMrrCalculator.Counts(Office(status: SubscriptionStatus.Cancelled)));
        Assert.True(ContractedMrrCalculator.Counts(Office(status: SubscriptionStatus.PastDue)));
    }

    [Fact]
    public void Yearly_charges_count_as_a_twelfth()
    {
        var office = Office(
            cycle: BillingCycle.Yearly,
            baseCents: 120_000,
            addOns: [new MrrAddOnLine(12_000, 2, BillingCycle.Yearly, "USD")]
        );

        Assert.Equal(12_000m, ContractedMrrCalculator.MonthlyCents(office));
    }

    [Fact]
    public void Nets_the_active_discount_from_the_charges_it_covers()
    {
        var addOn = new MrrAddOnLine(1_000, 5, BillingCycle.Monthly, "USD");
        var baseOnly = Office(addOns: [addOn], discount: new MrrDiscountTerms(2_000, null, null, CoversAddOns: false));
        var everything = Office(addOns: [addOn], discount: new MrrDiscountTerms(2_000, null, null, CoversAddOns: true));
        var fixedAmount = Office(discount: new MrrDiscountTerms(null, 2_500, "USD", CoversAddOns: false));

        Assert.Equal(13_000m, ContractedMrrCalculator.MonthlyCents(baseOnly));
        Assert.Equal(12_000m, ContractedMrrCalculator.MonthlyCents(everything));
        Assert.Equal(7_500m, ContractedMrrCalculator.MonthlyCents(fixedAmount));
    }

    private static MrrOffice Office(
        SubscriptionStatus status = SubscriptionStatus.Active,
        bool billingHeld = false,
        bool closed = false,
        BillingCycle cycle = BillingCycle.Monthly,
        long baseCents = 10_000,
        IReadOnlyList<MrrAddOnLine>? addOns = null,
        MrrDiscountTerms? discount = null
    ) =>
        new(Guid.NewGuid(), "enterprise", status, billingHeld, closed, cycle, baseCents, "USD", addOns ?? [], discount);
}
