using TaxVision.Subscription.Application.Usage;
using TaxVision.Subscription.Domain.AddOns;
using TaxVision.Subscription.Domain.Entitlements;
using TaxVision.Subscription.Domain.Plans;
using TaxVision.Subscription.Domain.ValueObjects;
using TaxVision.Subscription.Tests.TestDoubles;
using Xunit;

namespace TaxVision.Subscription.Tests.Application;

/// <summary>
/// Desglose comercial de <c>me/usage</c> (solo con <c>billing.view</c>): valor de la edición contratada, aporte de
/// los add-ons activos y add-ons de cuota a la venta que amplían cada clave.
/// </summary>
public sealed class UsageCommercialDetailReaderTests
{
    [Fact]
    public async Task Splits_plan_value_and_add_on_contribution_and_lists_what_can_be_bought()
    {
        var tenantId = Guid.NewGuid();
        var plan = AddOnTestCatalog.PlanWith("starter", ["documents"]);
        var seats = QuotaAddOn("addon.seats.extra", "seats.max", "2");
        var documents = QuotaAddOn("addon.financial.documents", "financial.documents_per_month", "50");
        var reader = new UsageCommercialDetailReader(
            new FakeSubscriptionRepo(AddOnTestCatalog.ActiveSubscription(tenantId, plan)),
            new FakePlanRepo(plan),
            new FakeModuleRepo(AddOnTestCatalog.Modules(["documents"])),
            new FakeTenantAddOnRepo([AddOnTestCatalog.Owned(tenantId, seats)]),
            new FakeAddOnDefinitionRepository(seats, documents)
        );

        var details = await reader.ReadAsync(tenantId);

        Assert.Equal("5", details["seats.max"].PlanValue);
        Assert.Equal("2", details["seats.max"].AddOnsValue);
        Assert.Equal(["addon.seats.extra"], details["seats.max"].PurchasableAddOnCodes);
        // La edición no la lista: rige el valor de plataforma heredado.
        Assert.NotNull(details["financial.documents_per_month"].PlanValue);
        Assert.Null(details["financial.documents_per_month"].AddOnsValue);
        Assert.Equal(["addon.financial.documents"], details["financial.documents_per_month"].PurchasableAddOnCodes);
    }

    [Fact]
    public async Task Without_a_subscription_there_is_no_breakdown()
    {
        var reader = new UsageCommercialDetailReader(
            new FakeSubscriptionRepo(null),
            new FakePlanRepo(null),
            new FakeModuleRepo(),
            new FakeTenantAddOnRepo([]),
            new FakeAddOnDefinitionRepository()
        );

        Assert.Empty(await reader.ReadAsync(Guid.NewGuid()));
    }

    private static AddOnDefinition QuotaAddOn(string code, string key, string value)
    {
        var nowUtc = DateTime.UtcNow;
        var definition = AddOnDefinition
            .Create(
                AddOnCode.Create(code).Value,
                code,
                code,
                "quota",
                false,
                [BillingCycle.Monthly],
                Guid.Empty,
                nowUtc
            )
            .Value;
        definition.AddEntitlementDefinition(
            AddOnEntitlementDefinition
                .Create(
                    definition.Id,
                    EntitlementKey.Create(key).Value,
                    EntitlementValueType.Int,
                    value,
                    AddOnMergeStrategy.Sum
                )
                .Value
        );
        definition.AddPriceTier(
            AddOnPriceTier.Create(definition.Id, BillingCycle.Monthly, 1, null, Money.Create(19m, "USD").Value).Value
        );
        definition.Publish(Guid.Empty, nowUtc);
        return definition;
    }
}
