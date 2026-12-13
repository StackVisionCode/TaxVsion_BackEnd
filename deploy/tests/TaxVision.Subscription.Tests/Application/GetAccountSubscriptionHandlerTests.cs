using TaxVision.Subscription.Application.Subscriptions.Queries;
using TaxVision.Subscription.Domain.AddOns;
using TaxVision.Subscription.Domain.Catalog;
using TaxVision.Subscription.Domain.Entitlements;
using TaxVision.Subscription.Domain.Plans;
using TaxVision.Subscription.Domain.Seats;
using TaxVision.Subscription.Domain.Subscriptions;
using TaxVision.Subscription.Domain.ValueObjects;
using TaxVision.Subscription.Tests.TestDoubles;
using Xunit;

namespace TaxVision.Subscription.Tests.Application;

/// <summary>
/// Read model del Account. Lo que importa por estado: el plan que se muestra es el CONTRATADO, un add-on
/// que el plan ya trae no se puede comprar, y los asientos separan los del plan de los comprados.
/// </summary>
public sealed class GetAccountSubscriptionHandlerTests
{
    private static readonly Guid TenantId = Guid.NewGuid();

    private static readonly Module[] ModuleCatalog =
    [
        CoreModule("customers"),
        CoreModule("documents"),
        CoreModule("comms"),
        CommercialModule("email"),
        CommercialModule("meetings"),
    ];

    private static Module CoreModule(string code) => Module.Create(code, code, code).Value;

    private static Module CommercialModule(string code)
    {
        var module = Module.Create(code, code, code).Value;
        module.MarkAsCommercial();
        return module;
    }

    [Fact]
    public async Task Returns_the_contracted_plan_not_the_newest_published_one()
    {
        var plan = PlanWith("pro", "Pro", monthlyPrice: 49m, seatsMax: 5, modules: ["documents"]);
        var contracted = plan.GetPublishedVersion()!;
        var subscription = ActiveSubscription(plan, contracted);
        // El catálogo sube de precio y de límites: el tenant sigue con lo que firmó.
        PublishNewerVersion(plan, monthlyPrice: 99m, seatsMax: 50);

        var result = await HandleAsync(plan, subscription);

        Assert.True(result.IsSuccess);
        Assert.Equal(4900, result.Value.Plan.CurrentCyclePriceCents);
        Assert.Equal("USD", result.Value.Plan.Currency);
        Assert.Equal(5, result.Value.Seats.IncludedInPlan);
        Assert.Equal("Active", result.Value.Plan.Status);
        Assert.False(result.Value.Plan.BillingAccessBlocked);
    }

    // D4: el cliente conserva precio Y módulos de lo que firmó. Una edición nueva no le da ni le quita nada.
    // F8: la cuenta muestra el plan contratado aunque ya no esté a la venta y compara por rango.
    [Fact]
    public async Task The_contracted_plan_carries_its_sales_rank()
    {
        var plan = PlanWith("pro", "Pro", monthlyPrice: 49m, seatsMax: 5, modules: ["documents"]);
        Assert.True(plan.SetSalesRank(SalesRank.Create(2).Value, Guid.Empty, DateTime.UtcNow).IsSuccess);
        var subscription = ActiveSubscription(plan, plan.GetPublishedVersion()!);

        var result = await HandleAsync(plan, subscription);

        Assert.True(result.IsSuccess);
        Assert.Equal(2, result.Value.Plan.Rank);
    }

    // D6: el landing ofrece cambiar de ciclo solo si la edición firmada tiene precio en ese ciclo.
    // La edición admite Monthly y Yearly, pero solo tiene precio mensual (caso de una edición vieja).
    [Fact]
    public async Task The_contracted_plan_lists_only_the_cycles_its_edition_has_a_price_for()
    {
        var plan = PlanWith("pro", "Pro", monthlyPrice: 49m, seatsMax: 5, modules: ["documents"]);
        var subscription = ActiveSubscription(plan, plan.GetPublishedVersion()!);

        var result = await HandleAsync(plan, subscription);

        Assert.True(result.IsSuccess);
        Assert.Equal(["Monthly"], result.Value.Plan.BillingCycles);
    }

    [Fact]
    public async Task The_price_and_the_modules_stay_contracted()
    {
        var plan = PlanWith("enterprise", "Enterprise", monthlyPrice: 199m, seatsMax: 25, modules: ["email"]);
        var contracted = plan.GetPublishedVersion()!;
        var subscription = ActiveSubscription(plan, contracted);
        PublishNewerVersionWithModules(plan, monthlyPrice: 299m, seatsMax: 25, modules: ["email", "meetings"]);

        var result = await HandleAsync(plan, subscription);

        Assert.True(result.IsSuccess);
        Assert.Equal(19900, result.Value.Plan.CurrentCyclePriceCents);
        Assert.Contains("email", result.Value.Plan.EnabledModules);
        Assert.DoesNotContain("meetings", result.Value.Plan.EnabledModules);
        // Los módulos base siempre vienen, aunque la edición firmada no los liste.
        Assert.Contains("comms", result.Value.Plan.EnabledModules);
    }

    // La pantalla, la venta de add-ons y el gate leen la misma regla: lo que no tiene, se le puede vender.
    [Fact]
    public async Task An_add_on_for_a_module_only_the_new_edition_includes_stays_for_sale()
    {
        var plan = PlanWith("enterprise", "Enterprise", monthlyPrice: 199m, seatsMax: 25, modules: ["email"]);
        var subscription = ActiveSubscription(plan, plan.GetPublishedVersion()!);
        PublishNewerVersionWithModules(plan, monthlyPrice: 199m, seatsMax: 25, modules: ["email", "meetings"]);

        var result = await HandleAsync(
            plan,
            subscription,
            addOns: [ModuleAddOn("addon-meetings", "meetings", monthly: 29m)]
        );

        Assert.True(result.IsSuccess);
        var meetings = result.Value.AddOns.Single(addOn => addOn.Code == "addon-meetings");
        Assert.Equal(AddOnEligibility.Available, meetings.Eligibility);
    }

    // Aceptación de la fase: en un plan que ya trae el módulo, el add-on no se ofrece.
    [Fact]
    public async Task An_add_on_whose_modules_the_plan_already_has_is_included()
    {
        var plan = PlanWith("enterprise", "Enterprise", monthlyPrice: 199m, seatsMax: 25, modules: ["email"]);
        var subscription = ActiveSubscription(plan, plan.GetPublishedVersion()!);

        var result = await HandleAsync(plan, subscription, addOns: [ModuleAddOn("email.addon", "email", monthly: 29m)]);

        var addOn = Assert.Single(result.Value.AddOns);
        Assert.Equal(AddOnEligibility.Included, addOn.Eligibility);
        Assert.Null(addOn.TenantAddOnId);
    }

    [Fact]
    public async Task An_add_on_the_plan_does_not_cover_is_available_with_its_catalog_price()
    {
        var plan = PlanWith("starter", "Starter", monthlyPrice: 29m, seatsMax: 3, modules: ["documents"]);
        var subscription = ActiveSubscription(plan, plan.GetPublishedVersion()!);

        var result = await HandleAsync(plan, subscription, addOns: [ModuleAddOn("email.addon", "email", monthly: 29m)]);

        var addOn = Assert.Single(result.Value.AddOns);
        Assert.Equal(AddOnEligibility.Available, addOn.Eligibility);
        Assert.Equal(2900, addOn.UnitAmountCents);
        Assert.Equal("USD", addOn.Currency);
    }

    [Fact]
    public async Task An_owned_add_on_is_active_and_shows_what_the_tenant_pays()
    {
        var plan = PlanWith("starter", "Starter", monthlyPrice: 29m, seatsMax: 3, modules: ["documents"]);
        var subscription = ActiveSubscription(plan, plan.GetPublishedVersion()!);
        var definition = ModuleAddOn("email.addon", "email", monthly: 29m);
        // Lo compró cuando costaba menos: la pantalla tiene que decir lo que paga, no el precio de hoy.
        var owned = TenantAddOn
            .Purchase(
                TenantId,
                definition,
                1,
                Money.Create(19m, "USD").Value,
                BillingCycle.Monthly,
                true,
                Guid.Empty,
                DateTime.UtcNow
            )
            .Value;

        var result = await HandleAsync(plan, subscription, addOns: [definition], owned: [owned]);

        var addOn = Assert.Single(result.Value.AddOns);
        Assert.Equal(AddOnEligibility.Active, addOn.Eligibility);
        Assert.Equal(1900, addOn.UnitAmountCents);
        Assert.Equal(owned.Id, addOn.TenantAddOnId);
        Assert.True(addOn.AutoRenew);
    }

    [Fact]
    public async Task A_cancelled_add_on_still_shows_until_its_paid_period_ends_without_renewing()
    {
        // D-89 (PW-25): cancelado sigue activo hasta el fin de lo pagado y no se renueva.
        var plan = PlanWith("starter", "Starter", monthlyPrice: 29m, seatsMax: 3, modules: ["documents"]);
        var subscription = ActiveSubscription(plan, plan.GetPublishedVersion()!);
        var definition = ModuleAddOn("email.addon", "email", monthly: 29m);
        var owned = TenantAddOn
            .Purchase(
                TenantId,
                definition,
                1,
                Money.Create(19m, "USD").Value,
                BillingCycle.Monthly,
                true,
                Guid.Empty,
                DateTime.UtcNow
            )
            .Value;
        Assert.True(owned.CancelActive("no longer needed", Guid.Empty, DateTime.UtcNow).IsSuccess);

        var result = await HandleAsync(plan, subscription, addOns: [definition], owned: [owned]);

        var addOn = Assert.Single(result.Value.AddOns);
        Assert.Equal(AddOnEligibility.Active, addOn.Eligibility);
        Assert.Equal(owned.Id, addOn.TenantAddOnId);
        Assert.False(addOn.AutoRenew);
        Assert.Equal(owned.CurrentPeriodEndUtc, addOn.CurrentPeriodEndUtc);
    }

    [Fact]
    public async Task Counts_the_purchased_seats_apart_from_the_ones_the_plan_brings()
    {
        var plan = PlanWith("pro", "Pro", monthlyPrice: 49m, seatsMax: 5, modules: []);
        var subscription = ActiveSubscription(plan, plan.GetPublishedVersion()!);
        var seats = new CapturingSeatRepo();
        await seats.AddAsync(PurchasedSeat());
        var cancelled = PurchasedSeat();
        Assert.True(cancelled.CancelBeforeActivation("Not needed", Guid.Empty, DateTime.UtcNow).IsSuccess);
        await seats.AddAsync(cancelled);

        var result = await HandleAsync(plan, subscription, seats: seats);

        Assert.Equal(5, result.Value.Seats.IncludedInPlan);
        Assert.Equal(1, result.Value.Seats.Purchased); // el cancelado ya no se paga
        Assert.Equal(6, result.Value.Seats.Total);
    }

    [Fact]
    public async Task A_suspended_subscription_reports_the_access_as_blocked()
    {
        var plan = PlanWith("pro", "Pro", monthlyPrice: 49m, seatsMax: 5, modules: []);
        var subscription = ActiveSubscription(plan, plan.GetPublishedVersion()!);
        Assert.True(subscription.SuspendForPolicyViolation("Unpaid", Guid.Empty, DateTime.UtcNow).IsSuccess);

        var result = await HandleAsync(plan, subscription);

        Assert.Equal("Suspended", result.Value.Plan.Status);
        Assert.True(result.Value.Plan.BillingAccessBlocked);
    }

    [Fact]
    public async Task Fails_when_the_tenant_has_no_subscription()
    {
        var plan = PlanWith("pro", "Pro", monthlyPrice: 49m, seatsMax: 5, modules: []);

        var result = await GetAccountSubscriptionHandler.Handle(
            new GetAccountSubscriptionQuery(TenantId),
            new FakeSubscriptionRepo(subscription: null),
            new FakePlanRepo(plan),
            new FakeModuleRepo(ModuleCatalog),
            new CapturingSeatRepo(),
            new FakeAddOnDefinitionRepository(),
            new FakeTenantAddOnRepo(),
            new FakeSeatPurchaseIntentRepository(),
            new FakeAddOnPurchaseIntentRepository(),
            new FakeEntitlementOverrideRepo(),
            new InMemoryCapabilityAvailability(),
            CancellationToken.None
        );

        Assert.True(result.IsFailure);
        Assert.Equal("Subscription.NotFound", result.Error.Code);
    }

    // Sin intenciones abiertas la lista es un array vacío, no null: el front siempre itera.
    [Fact]
    public async Task No_pending_add_on_checkouts_returns_an_empty_list()
    {
        var plan = PlanWith("pro", "Pro", monthlyPrice: 49m, seatsMax: 5, modules: []);
        var subscription = ActiveSubscription(plan, plan.GetPublishedVersion()!);

        var result = await HandleAsync(plan, subscription);

        Assert.True(result.IsSuccess);
        Assert.NotNull(result.Value.OpenAddOnCheckouts);
        Assert.Empty(result.Value.OpenAddOnCheckouts);
    }

    // Dos add-ons distintos pueden estar en curso a la vez: ambas intenciones aparecen y en orden de creación.
    [Fact]
    public async Task Two_open_add_on_intents_appear_in_creation_order()
    {
        var plan = PlanWith("pro", "Pro", monthlyPrice: 49m, seatsMax: 5, modules: []);
        var subscription = ActiveSubscription(plan, plan.GetPublishedVersion()!);
        var smsDef = ModuleAddOn("sms.addon", "sms", monthly: 29m);
        var emailDef = ModuleAddOn("email.addon", "email", monthly: 29m);
        var now = DateTime.UtcNow;
        var older = OpenIntent(smsDef, totalCents: 1000, createdAt: now.AddMinutes(-10), expiresAt: now.AddHours(1));
        var newer = OpenIntent(emailDef, totalCents: 2000, createdAt: now.AddMinutes(-1), expiresAt: now.AddHours(1));
        var intents = new FakeAddOnPurchaseIntentRepository(newer, older);

        var result = await HandleAsync(plan, subscription, addOns: [smsDef, emailDef], intents: intents);

        Assert.True(result.IsSuccess);
        Assert.Collection(
            result.Value.OpenAddOnCheckouts,
            first => Assert.Equal("sms.addon", first.AddOnCode),
            second => Assert.Equal("email.addon", second.AddOnCode)
        );
        Assert.Equal("sms.addon", result.Value.OpenAddOnCheckouts[0].AddOnDisplayName);
    }

    // Una intención aprovisionada ya no está abierta, aunque viva en la misma tabla.
    [Fact]
    public async Task A_provisioned_intent_is_not_listed_as_open()
    {
        var plan = PlanWith("pro", "Pro", monthlyPrice: 49m, seatsMax: 5, modules: []);
        var subscription = ActiveSubscription(plan, plan.GetPublishedVersion()!);
        var smsDef = ModuleAddOn("sms.addon", "sms", monthly: 29m);
        var now = DateTime.UtcNow;
        var open = OpenIntent(smsDef, totalCents: 1000, createdAt: now.AddMinutes(-5), expiresAt: now.AddHours(1));
        var provisioned = OpenIntent(
            smsDef,
            totalCents: 1000,
            createdAt: now.AddMinutes(-20),
            expiresAt: now.AddHours(1)
        );
        Assert.True(provisioned.MarkPaid(now.AddMinutes(-10)).IsSuccess);
        Assert.True(provisioned.MarkProvisioned(Guid.NewGuid(), now.AddMinutes(-10)).IsSuccess);
        var intents = new FakeAddOnPurchaseIntentRepository(open, provisioned);

        var result = await HandleAsync(plan, subscription, addOns: [smsDef], intents: intents);

        var only = Assert.Single(result.Value.OpenAddOnCheckouts);
        Assert.Equal(open.Id, only.IntentId);
    }

    // Una Pending con la sesión vencida es trabajo para el sweeper, no para la pantalla.
    [Fact]
    public async Task A_pending_intent_with_an_expired_checkout_is_not_listed()
    {
        var plan = PlanWith("pro", "Pro", monthlyPrice: 49m, seatsMax: 5, modules: []);
        var subscription = ActiveSubscription(plan, plan.GetPublishedVersion()!);
        var smsDef = ModuleAddOn("sms.addon", "sms", monthly: 29m);
        var now = DateTime.UtcNow;
        var expired = OpenIntent(smsDef, totalCents: 1000, createdAt: now.AddHours(-2), expiresAt: now.AddMinutes(-5));
        var intents = new FakeAddOnPurchaseIntentRepository(expired);

        var result = await HandleAsync(plan, subscription, addOns: [smsDef], intents: intents);

        Assert.Empty(result.Value.OpenAddOnCheckouts);
    }

    // Una subida de tamaño abierta dice qué paquete sube, para reabrirla con otro proveedor.
    [Fact]
    public async Task An_open_tier_upgrade_says_which_add_on_it_upgrades()
    {
        var plan = PlanWith("pro", "Pro", monthlyPrice: 49m, seatsMax: 5, modules: []);
        var subscription = ActiveSubscription(plan, plan.GetPublishedVersion()!);
        var small = ModuleAddOn("storage.small", "storage", monthly: 3m);
        var large = ModuleAddOn("storage.large", "storage", monthly: 6m);
        var now = DateTime.UtcNow;
        var owned = TenantAddOn
            .Purchase(TenantId, small, 1, Money.Create(3m, "USD").Value, BillingCycle.Monthly, true, Guid.Empty, now)
            .Value;
        var change = new AddOnTierChangePlan(
            AddOnTierChangeDirection.Upgrade,
            Money.Create(6m, "USD").Value,
            Money.Create(2m, "USD").Value,
            now
        );
        var upgrade = AddOnPurchaseIntent.CreateTierUpgrade(owned, large, change, Guid.Empty, now).Value;
        upgrade.AttachCheckout(Guid.NewGuid(), "https://pay/x", now.AddHours(1), now, "PayPal");

        var result = await HandleAsync(
            plan,
            subscription,
            addOns: [small, large],
            owned: [owned],
            intents: new FakeAddOnPurchaseIntentRepository(upgrade)
        );

        var open = Assert.Single(result.Value.OpenAddOnCheckouts);
        Assert.Equal(owned.Id, open.UpgradesTenantAddOnId);
        Assert.Equal("PayPal", open.CheckoutProvider);
    }

    // La compra de asientos abierta dice con qué proveedor se empezó, para ofrecer el otro.
    [Fact]
    public async Task An_open_seat_purchase_says_its_provider()
    {
        var plan = PlanWith("pro", "Pro", monthlyPrice: 49m, seatsMax: 5, modules: []);
        var subscription = ActiveSubscription(plan, plan.GetPublishedVersion()!);
        var now = DateTime.UtcNow;
        var intent = SeatPurchaseIntent
            .Create(
                TenantId,
                SeatType.Standard,
                1,
                autoRenew: true,
                Money.Create(15m, "USD").Value,
                BillingCycle.Monthly,
                Money.Create(15m, "USD").Value,
                Guid.Empty,
                now
            )
            .Value;
        intent.AttachCheckout(Guid.NewGuid(), "https://www.sandbox.paypal.com/x", now.AddHours(1), now, "PayPal");

        var result = await HandleAsync(plan, subscription, seatIntents: new FakeSeatPurchaseIntentRepository(intent));

        Assert.Equal("PayPal", result.Value.OpenSeatCheckout!.CheckoutProvider);
    }

    private static AddOnPurchaseIntent OpenIntent(
        AddOnDefinition definition,
        long totalCents,
        DateTime createdAt,
        DateTime expiresAt
    )
    {
        var intent = AddOnPurchaseIntent
            .Create(
                TenantId,
                definition,
                quantity: 1,
                autoRenew: true,
                Money.Create(29m, "USD").Value,
                BillingCycle.Monthly,
                Money.FromCents(totalCents, "USD"),
                requestedByUserId: Guid.Empty,
                nowUtc: createdAt
            )
            .Value;
        intent.AttachCheckout(Guid.NewGuid(), "https://pay/x", expiresAt, createdAt);
        return intent;
    }

    private static Task<BuildingBlocks.Results.Result<AccountSubscriptionResponse>> HandleAsync(
        SubscriptionPlan plan,
        TenantSubscription subscription,
        AddOnDefinition[]? addOns = null,
        TenantAddOn[]? owned = null,
        CapturingSeatRepo? seats = null,
        FakeAddOnPurchaseIntentRepository? intents = null,
        FakeSeatPurchaseIntentRepository? seatIntents = null
    ) =>
        GetAccountSubscriptionHandler.Handle(
            new GetAccountSubscriptionQuery(TenantId),
            new FakeSubscriptionRepo(subscription),
            new FakePlanRepo(plan),
            new FakeModuleRepo(ModuleCatalog),
            seats ?? new CapturingSeatRepo(),
            new FakeAddOnDefinitionRepository(addOns ?? []),
            new FakeTenantAddOnRepo(owned ?? []),
            seatIntents ?? new FakeSeatPurchaseIntentRepository(),
            intents ?? new FakeAddOnPurchaseIntentRepository(),
            new FakeEntitlementOverrideRepo(),
            new InMemoryCapabilityAvailability(),
            CancellationToken.None
        );

    private static SubscriptionPlan PlanWith(
        string code,
        string name,
        decimal monthlyPrice,
        int seatsMax,
        string[] modules
    )
    {
        var nowUtc = DateTime.UtcNow;
        var plan = SubscriptionPlan
            .Create(PlanCode.Create(code).Value, name, $"{name} plan", PlanTier.Starter, Guid.Empty, nowUtc)
            .Value;
        var version = SubscriptionPlanVersion.Create(plan.Id, 1, 14, [BillingCycle.Monthly, BillingCycle.Yearly]).Value;
        AddEntitlements(version, monthlyPrice, seatsMax, modules);
        PlanTestData.EnsurePublishableFeature(version);
        plan.AddVersion(version, Guid.Empty, nowUtc);
        plan.PublishVersion(version.Id, nowUtc, Guid.Empty, nowUtc);
        return plan;
    }

    private static void PublishNewerVersion(SubscriptionPlan plan, decimal monthlyPrice, int seatsMax) =>
        PublishNewerVersionWithModules(plan, monthlyPrice, seatsMax, modules: []);

    private static void PublishNewerVersionWithModules(
        SubscriptionPlan plan,
        decimal monthlyPrice,
        int seatsMax,
        string[] modules
    )
    {
        var nowUtc = DateTime.UtcNow;
        var version = SubscriptionPlanVersion.Create(plan.Id, 2, 14, [BillingCycle.Monthly, BillingCycle.Yearly]).Value;
        AddEntitlements(version, monthlyPrice, seatsMax, modules);
        PlanTestData.EnsurePublishableFeature(version);
        plan.AddVersion(version, Guid.Empty, nowUtc);
        plan.PublishVersion(version.Id, nowUtc, Guid.Empty, nowUtc);
    }

    private static void AddEntitlements(
        SubscriptionPlanVersion version,
        decimal monthlyPrice,
        int seatsMax,
        string[] modules
    )
    {
        version.AddEntitlementDefinition(
            PlanEntitlementDefinition
                .Create(
                    version.Id,
                    EntitlementKey.Create("seats.max").Value,
                    EntitlementValueType.Int,
                    seatsMax.ToString(),
                    "seats.max"
                )
                .Value
        );
        foreach (var module in modules)
        {
            version.AddFeature(
                PlanFeature.Create(version.Id, EntitlementKey.Create($"module.{module}").Value, true, module).Value
            );
        }
        version.AddPriceTier(
            PlanPriceTier
                .Create(version.Id, BillingCycle.Monthly, 1, null, Money.Create(monthlyPrice, "USD").Value)
                .Value
        );
    }

    private static TenantSubscription ActiveSubscription(SubscriptionPlan plan, SubscriptionPlanVersion version)
    {
        var nowUtc = DateTime.UtcNow;
        return TenantSubscription
            .ActivateImmediately(
                TenantId,
                plan,
                version,
                BillingCycle.Monthly,
                nowUtc,
                nowUtc.AddDays(30),
                Guid.Empty,
                nowUtc
            )
            .Value;
    }

    private static AddOnDefinition ModuleAddOn(string code, string module, decimal monthly)
    {
        var nowUtc = DateTime.UtcNow;
        var definition = AddOnDefinition
            .Create(
                AddOnCode.Create(code).Value,
                code,
                code,
                "module",
                false,
                [BillingCycle.Monthly, BillingCycle.Yearly],
                Guid.Empty,
                nowUtc
            )
            .Value;
        definition.AddFeature(
            AddOnFeature.Create(definition.Id, EntitlementKey.Create($"module.{module}").Value, true).Value
        );
        definition.AddPriceTier(
            AddOnPriceTier
                .Create(definition.Id, BillingCycle.Monthly, 1, null, Money.Create(monthly, "USD").Value)
                .Value
        );
        definition.Publish(Guid.Empty, nowUtc);
        return definition;
    }

    private static SubscriptionSeat PurchasedSeat() =>
        SubscriptionSeat
            .Purchase(
                TenantId,
                SeatType.Standard,
                SeatSourceType.Plan,
                sourceReferenceId: null,
                Money.Create(15m, "USD").Value,
                BillingCycle.Monthly,
                autoRenew: true,
                Guid.Empty,
                DateTime.UtcNow
            )
            .Value;
}
