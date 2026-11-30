using TaxVision.Subscription.Application.AddOns;
using TaxVision.Subscription.Application.Common;
using TaxVision.Subscription.Application.Subscriptions.Renewals;
using TaxVision.Subscription.Domain.AddOns;
using TaxVision.Subscription.Domain.ValueObjects;
using TaxVision.Subscription.Tests.TestDoubles;

namespace TaxVision.Subscription.Tests.Application;

/// <summary>
/// PRC-07: las líneas de cobro de planes y add-ons llevan también el nombre en español del catálogo (<c>labels</c>),
/// para que el recibo de una oficina en español no lo muestre en inglés. Sin texto en español, el campo va vacío.
/// </summary>
public sealed class SpanishChargeLineNamesTests
{
    private static readonly DateTime Now = DateTime.UtcNow;
    private static readonly DateTime PlanEnd = Now.AddHours(-1);

    [Fact]
    public void A_purchase_line_carries_the_spanish_name()
    {
        var line = PurchaseChargeLine.For(
            RenewalBundle.AddOnTarget,
            "External Drive",
            "External Drive",
            1,
            900,
            null,
            BillingCycle.Monthly,
            Now,
            Now.AddDays(10),
            detailEs: "Nube externa"
        );

        Assert.Equal(("External Drive", "Nube externa"), (line.Detail, line.DetailEs));
    }

    [Fact]
    public void The_renewal_bundle_carries_the_spanish_names_of_the_plan_and_its_addons()
    {
        var tenantId = Guid.NewGuid();
        var plan = TestSubscriptions.Active(tenantId, PlanEnd.AddMonths(-1), PlanEnd);
        var definition = CommercialCatalogFixture.Published(CommercialAddOnCatalog.ExternalDrive);
        var owned = TenantAddOn
            .Purchase(
                tenantId,
                definition,
                1,
                Money.Create(9m, "USD").Value,
                BillingCycle.Monthly,
                true,
                Guid.Empty,
                PlanEnd.AddMonths(-1)
            )
            .Value;
        owned.CoTermTo(PlanEnd, Guid.Empty, Now);

        var extras = RenewalBundle.Begin(
            plan,
            "subscription-renewal-x",
            [],
            [owned],
            new Dictionary<string, string> { [definition.Code.Value] = "External Drive" },
            Now,
            new Dictionary<string, string> { [definition.Code.Value] = "Nube externa" }
        );
        var lines = RenewalBundle.LinesWithPlan(plan, "Enterprise", 9_900, null, extras, planNameEs: "Empresarial");

        Assert.Equal("Empresarial", lines[0].DetailEs);
        Assert.Equal("Nube externa", lines[1].DetailEs);
    }

    [Fact]
    public void The_addon_charge_notice_carries_the_spanish_name()
    {
        var definition = CommercialCatalogFixture.Published(CommercialAddOnCatalog.ExternalDrive);
        var owned = PricedHoldings.AddOn(definition, 9m, BillingCycle.Monthly, Now);

        var due = AddOnRenewalDue.For(
            owned,
            "External Drive",
            Now,
            Now.AddMonths(1),
            "addon-renewal-key",
            new DiscountedCharge(900, 900, 0, null, null),
            "corr",
            addOnNameEs: " Nube externa "
        );

        Assert.Equal("Nube externa", due.AddOnNameEs);
    }
}
