using TaxVision.Subscription.Application.Subscriptions.Renewals;
using TaxVision.Subscription.Domain.AddOns;
using TaxVision.Subscription.Domain.ValueObjects;
using TaxVision.Subscription.Tests.TestDoubles;

namespace TaxVision.Subscription.Tests.Application;

/// <summary>
/// COM-F8-W (dueño, 2026-11-30): retirar un add-on solo deja de venderlo. Quien lo tiene lo conserva y lo sigue
/// renovando con el precio que pagó y con su nombre comercial en el recibo.
/// </summary>
public sealed class WithdrawnAddOnRenewalTests
{
    private static readonly Guid TenantId = Guid.NewGuid();
    private static readonly DateTime Now = DateTime.UtcNow;
    private static readonly DateTime PlanEnd = Now.AddHours(-1);

    [Fact]
    public async Task A_withdrawn_addon_keeps_renewing_at_its_price_and_is_no_longer_sold()
    {
        var definition = CommercialCatalogFixture.Published(CommercialAddOnCatalog.ExternalDrive);
        var owned = TenantAddOn
            .Purchase(
                TenantId,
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
        // Después de comprarlo, el catálogo sube el precio y lo retira.
        definition.RevisePrices(
            Money.Create(12m, "USD").Value,
            Money.Create(120m, "USD").Value,
            "new price",
            Guid.Empty,
            Now
        );
        definition.Deprecate(Guid.Empty, Now);
        var plan = TestSubscriptions.Active(TenantId, PlanEnd.AddMonths(-1), PlanEnd);

        Assert.True(RenewalBundle.Includes(plan, owned));
        var extras = RenewalBundle.Begin(
            plan,
            "subscription-renewal-x",
            [],
            [owned],
            new Dictionary<string, string> { [definition.Code.Value] = definition.Name },
            Now
        );

        var line = Assert.Single(extras.Lines);
        Assert.Equal((900L, "External Drive"), (line.UnitAmountCents, line.Description));
        Assert.Equal(AddOnStatus.Active, owned.Status);
        Assert.Empty(await new FakeAddOnDefinitionRepository(definition).GetPublishedAsync());
    }
}
