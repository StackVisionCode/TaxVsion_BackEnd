using System.Globalization;
using TaxVision.Subscription.Application.Entitlements;
using TaxVision.Subscription.Application.Subscriptions.Renewals;
using TaxVision.Subscription.Domain.AddOns;
using TaxVision.Subscription.Domain.Catalog;
using TaxVision.Subscription.Domain.Entitlements;
using TaxVision.Subscription.Domain.Plans;
using TaxVision.Subscription.Domain.Subscriptions;
using TaxVision.Subscription.Domain.ValueObjects;
using TaxVision.Subscription.Infrastructure.Persistence;
using TaxVision.Subscription.Tests.TestDoubles;
using static TaxVision.Subscription.Tests.TestDoubles.CommercialCatalogFixture;

namespace TaxVision.Subscription.Tests.Application;

/// <summary>
/// Inv. 08 F1 (A-1, requisito del dueño): nunca se cobra N y se concede menos, en ningún add-on de cuota actual o
/// futuro. Recorre las definiciones del propio catálogo sembrado (comercial y de almacenamiento), así un add-on nuevo
/// queda cubierto sin tocar la prueba. Lo concedido sale de la foto (una sola regla genérica por merge) y lo cobrado,
/// del cargo inicial y de la renovación.
/// </summary>
public sealed class AddOnQuantityCoherenceTests
{
    public static TheoryData<string> QuotaAddOns()
    {
        var codes = new TheoryData<string>();
        foreach (
            var item in CommercialAddOnCatalog.All.Where(item => item.Category == CommercialAddOnCatalog.QuotaCategory)
        )
            codes.Add(item.Code);
        foreach (var storage in QuotaAddOnCatalog.All)
            codes.Add(storage.Code);
        return codes;
    }

    [Theory]
    [MemberData(nameof(QuotaAddOns))]
    public async Task Buying_three_units_grants_three_times_the_unit_and_charges_three_times_the_price(string code)
    {
        var definition = Definition(code);
        var subscription = ActiveOn(Pro());
        var grant = Assert.Single(definition.Entitlements);
        Assert.Equal(AddOnMergeStrategy.Sum, grant.MergeStrategy);

        var purchase = Buy(subscription, definition, quantity: 3);
        var granted = await GrantedAsync(subscription, definition, purchase.AddOn);
        var renewal = Renewal(subscription, purchase.AddOn);

        Assert.Equal(3 * Amount(grant), granted);
        Assert.Equal(3 * UnitCents(definition), purchase.Charge!.AmountCents);
        Assert.Equal(3 * UnitCents(definition), renewal);
    }

    [Theory]
    [MemberData(nameof(QuotaAddOns))]
    public async Task Separate_instances_and_quantities_combined_grant_what_is_charged(string code)
    {
        var definition = Definition(code);
        var subscription = ActiveOn(Pro());
        var grant = Assert.Single(definition.Entitlements);

        var first = Buy(subscription, definition, quantity: 2);
        var second = Buy(subscription, definition, quantity: 3);
        var granted = await GrantedAsync(subscription, definition, first.AddOn, second.AddOn);
        var renewal = Renewal(subscription, first.AddOn, second.AddOn);

        Assert.Equal(5 * Amount(grant), granted);
        Assert.Equal(5 * UnitCents(definition), first.Charge!.AmountCents + second.Charge!.AmountCents);
        Assert.Equal(5 * UnitCents(definition), renewal);
    }

    // El checkout hosteado y su cotización cobran lo mismo que la compra directa: precio × cantidad.
    [Theory]
    [MemberData(nameof(QuotaAddOns))]
    public void The_checkout_and_its_quote_charge_every_unit(string code)
    {
        var definition = Definition(code);
        var subscription = ActiveOn(Pro());

        var priced = TaxVision.Subscription.Application.AddOns.AddOnCheckoutPricing.Price(
            subscription,
            definition,
            3,
            subscription.CurrentPeriodStartUtc
        );

        Assert.Equal(3 * UnitCents(definition), priced.Value.Charge.GrossCents);
    }

    // Max, Or o Replace: la cantidad no cambia lo concedido, así que la definición no deja comprar más de uno.
    [Theory]
    [InlineData(AddOnMergeStrategy.Max)]
    [InlineData(AddOnMergeStrategy.Or)]
    [InlineData(AddOnMergeStrategy.Replace)]
    public void A_non_additive_addon_cannot_be_bought_by_quantity_nor_twice(AddOnMergeStrategy strategy)
    {
        var definition = NonAdditive(strategy, allowMultiple: true);
        var subscription = ActiveOn(Pro());

        var byQuantity = AddOnPurchasePolicy.Purchase(
            subscription,
            definition,
            2,
            true,
            Guid.Empty,
            subscription.CurrentPeriodStartUtc,
            null,
            (id, _) => $"k:{id:N}"
        );
        var once = Buy(subscription, definition, quantity: 1);

        Assert.Equal("AddOn.QuantityNotAdditive", byQuantity.Error.Code);
        Assert.False(definition.StacksByUnit);
        Assert.True(
            TaxVision.Subscription.Application.AddOns.AddOnEligibilityRules.AlreadyOwned(definition, [once.AddOn])
        );
    }

    [Theory]
    [InlineData(AddOnMergeStrategy.Max)]
    [InlineData(AddOnMergeStrategy.Or)]
    public void A_draft_that_does_not_add_per_unit_cannot_allow_buying_more_than_one(AddOnMergeStrategy strategy)
    {
        var definition = NonAdditive(strategy, allowMultiple: false, publish: false);

        var configured = definition.ConfigureDraft(
            new AddOnDraftSettings(true, 5, null, AddOnPrerequisiteSet.None, null, 0),
            Guid.NewGuid(),
            DateTime.UtcNow
        );

        Assert.Equal("AddOn.MultipleNeedsSum", configured.Error.Code);
    }

    private static AddOnDefinition Definition(string code)
    {
        var storage = QuotaAddOnCatalog.All.FirstOrDefault(item => item.Code == code);
        return storage is null
            ? Published(code)
            : SubscriptionAddOnCatalogSeeder.BuildQuotaDefinition(storage, DateTime.UtcNow);
    }

    private static SubscriptionPlan Pro()
    {
        var plan = Plan("pro", onSale: true, modules: CommercialModules);
        plan.RevisePlatformEntitlements(CommercialEditionMatrix.Pro, Guid.Empty, DateTime.UtcNow);
        return plan;
    }

    private static AddOnPurchase Buy(TenantSubscription subscription, AddOnDefinition definition, int quantity)
    {
        var bought = AddOnPurchasePolicy.Purchase(
            subscription,
            definition,
            quantity,
            true,
            Guid.Empty,
            subscription.CurrentPeriodStartUtc,
            null,
            (id, _) => $"k:{id:N}"
        );
        Assert.True(bought.IsSuccess, bought.IsFailure ? bought.Error.Code : null);
        return bought.Value;
    }

    // Lo que suman los add-ons a la clave en la foto: valor con add-ons menos valor sin ellos.
    private static async Task<long> GrantedAsync(
        TenantSubscription subscription,
        AddOnDefinition definition,
        params TenantAddOn[] addOns
    )
    {
        var key = definition.Entitlements.Single().Key.Value;
        var with = await ValueAsync(subscription, definition, addOns, key);
        var without = await ValueAsync(subscription, definition, [], key);
        return with - without;
    }

    private static async Task<long> ValueAsync(
        TenantSubscription subscription,
        AddOnDefinition definition,
        TenantAddOn[] addOns,
        string key
    )
    {
        var snapshot = await EntitlementSnapshotBuilder.BuildAsync(
            subscription.TenantId,
            new FakeSubscriptionRepo(subscription),
            new FakePlanRepo(PlanOf(subscription)),
            new FakeModuleRepo(Modules()),
            new FakeSeatRepo(),
            new FakeTenantAddOnRepo(addOns),
            new FakeAddOnDefinitionRepository(definition),
            new FakeEntitlementOverrideRepo(),
            new FakeSnapshotRepo(),
            CancellationToken.None
        );
        Assert.True(snapshot.IsSuccess, snapshot.IsFailure ? snapshot.Error.Message : null);
        var entry = snapshot.Value.Entries.FirstOrDefault(e => e.Key.Value == key);
        return entry is null ? 0 : long.Parse(entry.Value, CultureInfo.InvariantCulture);
    }

    private static readonly Dictionary<Guid, SubscriptionPlan> Plans = [];

    private static SubscriptionPlan PlanOf(TenantSubscription subscription) => Plans[subscription.PlanId];

    private static TenantSubscription ActiveOn(SubscriptionPlan plan)
    {
        lock (Plans)
            Plans[plan.Id] = plan;
        return CommercialCatalogFixture.ActiveOn(plan);
    }

    private static long Renewal(TenantSubscription subscription, params TenantAddOn[] addOns) =>
        RenewalBundle
            .Begin(subscription, "plan-key", [], addOns, new Dictionary<string, string>(), DateTime.UtcNow)
            .NetCents;

    private static long Amount(AddOnEntitlementDefinition grant) =>
        long.Parse(grant.Value, CultureInfo.InvariantCulture);

    private static long UnitCents(AddOnDefinition definition) =>
        (long)(definition.ResolveUnitPrice(BillingCycle.Monthly, 1).Value.Amount * 100m);

    private static AddOnDefinition NonAdditive(AddOnMergeStrategy strategy, bool allowMultiple, bool publish = true)
    {
        var nowUtc = DateTime.UtcNow;
        var definition = AddOnDefinition
            .Create(
                AddOnCode.Create($"addon.test.{strategy.ToString().ToLowerInvariant()}").Value,
                "Test",
                "Test",
                "quota",
                allowMultiple,
                [BillingCycle.Monthly],
                Guid.Empty,
                nowUtc
            )
            .Value;
        var (key, type, value) =
            strategy == AddOnMergeStrategy.Or
                ? ("feature.external_drive", EntitlementValueType.Bool, "True")
                : ("communication.max_concurrent_calls", EntitlementValueType.Int, "4");
        definition.AddEntitlementDefinition(
            AddOnEntitlementDefinition
                .Create(definition.Id, EntitlementKey.Create(key).Value, type, value, strategy)
                .Value
        );
        definition.AddPriceTier(
            AddOnPriceTier.Create(definition.Id, BillingCycle.Monthly, 1, null, Money.Create(5m, "USD").Value).Value
        );
        if (publish)
            definition.Publish(Guid.Empty, nowUtc);
        return definition;
    }
}
