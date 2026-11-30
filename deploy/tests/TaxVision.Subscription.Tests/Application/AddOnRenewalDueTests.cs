using TaxVision.Subscription.Application.AddOns;
using TaxVision.Subscription.Application.Common;
using TaxVision.Subscription.Domain.AddOns;
using TaxVision.Subscription.Domain.ValueObjects;
using TaxVision.Subscription.Tests.TestDoubles;

namespace TaxVision.Subscription.Tests.Application;

/// <summary>
/// PRC-03: el aviso de cobro de un add-on (el job de renovación y la compra directa) lleva el nombre comercial, las
/// unidades y el ciclo, para que el recibo nunca muestre el código interno.
/// </summary>
public sealed class AddOnRenewalDueTests
{
    [Fact]
    public void The_charge_carries_the_commercial_name_the_units_and_the_cycle()
    {
        var addOn = Owned(quantity: 3);
        var start = addOn.CurrentPeriodEndUtc;

        var due = AddOnRenewalDue.For(
            addOn,
            " Storage +10 GB ",
            start,
            start.AddMonths(1),
            "addon-renewal-key",
            new DiscountedCharge(8_700, 7_830, 870, "Code", "SAVE10"),
            "corr-1"
        );

        Assert.Equal("Storage +10 GB", due.AddOnName);
        Assert.Equal(3, due.Quantity);
        Assert.Equal("Monthly", due.BillingCycle);
        Assert.Equal(7_830, due.AmountCents);
        Assert.Equal(870, due.DiscountAmountCents);
        Assert.Equal(addOn.AddOnCode, due.AddOnCode);
        Assert.Equal("corr-1", due.CorrelationId);
    }

    [Fact]
    public void Without_a_name_the_charge_leaves_it_empty_instead_of_using_the_code()
    {
        var addOn = Owned(quantity: 1);

        var due = AddOnRenewalDue.For(
            addOn,
            "  ",
            addOn.CurrentPeriodEndUtc,
            addOn.CurrentPeriodEndUtc.AddMonths(1),
            "addon-renewal-key",
            DiscountedCharge.Full(2_900),
            "corr-1"
        );

        Assert.Null(due.AddOnName);
    }

    private static TenantAddOn Owned(int quantity) =>
        TenantAddOn
            .Purchase(
                Guid.NewGuid(),
                AddOnTestCatalog.QuotaAddOn("storage.extra_10gb", allowMultiple: true),
                quantity,
                Money.Create(29m, "USD").Value,
                BillingCycle.Monthly,
                autoRenew: true,
                Guid.Empty,
                DateTime.UtcNow
            )
            .Value;
}
