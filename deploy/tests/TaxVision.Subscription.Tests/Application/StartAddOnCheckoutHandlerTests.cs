using BuildingBlocks.Persistence;
using BuildingBlocks.Results;
using TaxVision.Subscription.Application.Abstractions;
using TaxVision.Subscription.Application.AddOns.Commands.StartAddOnCheckout;
using TaxVision.Subscription.Domain.AddOns;
using TaxVision.Subscription.Domain.Plans;
using TaxVision.Subscription.Domain.Settings;
using TaxVision.Subscription.Domain.Subscriptions;
using TaxVision.Subscription.Domain.ValueObjects;
using TaxVision.Subscription.Tests.TestDoubles;
using Xunit;

namespace TaxVision.Subscription.Tests.Application;

/// <summary>
/// La compra de un add-on por checkout hosteado: crea la intención, resuelve el prorrateo server-side y pide
/// la sesión a PaymentApp. El add-on NO nace acá — lo activa el webhook. Los guards de elegibilidad son los
/// mismos que en la compra off-session: no se pueden esquivar eligiendo este camino.
/// </summary>
public sealed class StartAddOnCheckoutHandlerTests
{
    // Corre el orquestador con los handlers reales de reserva y adjunto, como los enruta Wolverine.
    private static Task<Result<StartAddOnCheckoutResponse>> Start(
        StartAddOnCheckoutCommand command,
        ISubscriptionRepository subscriptions,
        IPlanRepository plans,
        IModuleRepository modules,
        IAddOnDefinitionRepository definitions,
        ISubscriptionTenantSettingsRepository settings,
        ITenantAddOnRepository tenantAddOns,
        IAddOnPurchaseIntentRepository intents,
        IAddOnCheckoutPaymentClient client,
        IUnitOfWork unitOfWork,
        CancellationToken ct,
        CapturingMessageBus? sharedBus = null
    )
    {
        var bus = sharedBus ?? new CapturingMessageBus();
        bus.OnInvoke = async (message, token) =>
            message switch
            {
                ReserveAddOnCheckoutCommand reserve => await ReserveAddOnCheckoutHandler.Handle(
                    reserve,
                    new TaxVision.Subscription.Application.AddOns.AddOnPurchaseEligibility(
                        subscriptions,
                        plans,
                        modules,
                        definitions,
                        settings,
                        tenantAddOns,
                        new FakeEntitlementOverrideRepo(),
                        new InMemoryCapabilityAvailability()
                    ),
                    intents,
                    unitOfWork,
                    token
                ),
                AttachAddOnCheckoutCommand attach => await AttachAddOnCheckoutHandler.Handle(
                    attach,
                    intents,
                    unitOfWork,
                    bus,
                    token
                ),
                _ => throw new NotSupportedException(),
            };
        return StartAddOnCheckoutHandler.Handle(command, bus, client, ct);
    }

    private static readonly Guid TenantId = Guid.NewGuid();

    // SUB-7: la intención ya está confirmada; repetir la compra reusa su clave.
    [Fact]
    public async Task A_provider_failure_keeps_the_intent_and_the_retry_reuses_its_key()
    {
        var scenario = Scenario();
        var failing = scenario with
        {
            Client = new FakeAddOnCheckoutPaymentClient(
                Result.Failure<AddOnCheckoutClientResult>(new Error("AddOn.Checkout.ProviderError", "boom"))
            ),
        };

        await HandleAsync(failing, quantity: 1);
        var retry = await HandleAsync(scenario, quantity: 1);

        Assert.True(retry.IsSuccess);
        Assert.Single(scenario.Intents.Added);
        Assert.Equal(failing.Client.LastRequest!.IdempotencyKey, scenario.Client.LastRequest!.IdempotencyKey);
    }

    [Fact]
    public async Task Creates_an_intent_and_returns_the_checkout_url_without_activating_the_add_on()
    {
        var scenario = Scenario();

        var result = await HandleAsync(scenario, quantity: 1);

        Assert.True(result.IsSuccess);
        Assert.Equal("https://pay.example/xyz", result.Value.CheckoutUrl);
        Assert.Single(scenario.Intents.Added);
        Assert.Equal(AddOnPurchaseIntentStatus.Pending, scenario.Intents.Added[0].Status);
        Assert.Empty(scenario.TenantAddOns.Added);
        Assert.Equal(scenario.Intents.Added[0].ProratedTotal.Cents, scenario.Client.LastRequest!.AmountCents);
        Assert.True(scenario.Client.LastRequest.AmountCents > 0);
    }

    // PRC-03: el recibo dice qué add-on es, su ciclo y hasta cuándo cubre el prorrateo.
    [Fact]
    public async Task The_checkout_line_names_the_add_on_with_its_cycle_and_the_prorated_period()
    {
        var scenario = Scenario();

        var result = await HandleAsync(scenario, quantity: 1);

        Assert.True(result.IsSuccess);
        var request = scenario.Client.LastRequest!;
        var line = Assert.Single(request.Lines!);
        Assert.Equal("AddOn", line.TargetKind);
        Assert.Equal(scenario.Definition.Name, line.Detail);
        Assert.Equal("Monthly", line.BillingCycle);
        Assert.Equal(scenario.Subscription.CurrentPeriodEndUtc, line.PeriodEndUtc);
        Assert.True(line.PeriodStartUtc <= DateTime.UtcNow);
        Assert.Equal(request.AmountCents + (request.DiscountAmountCents ?? 0), line.Quantity * line.UnitAmountCents);
    }

    // Guard del doble cobro: la MISMA compra devuelve la sesión viva en vez de abrir un segundo cobro.
    [Fact]
    public async Task The_same_purchase_reuses_the_open_session_instead_of_charging_twice()
    {
        var scenario = Scenario();
        var first = await HandleAsync(scenario, quantity: 1);

        var second = await HandleAsync(scenario, quantity: 1);

        Assert.True(second.IsSuccess);
        Assert.Equal(first.Value.AddOnPurchaseIntentId, second.Value.AddOnPurchaseIntentId);
        Assert.Equal(1, scenario.Client.CreateCalls);
        Assert.Single(scenario.Intents.Added);
    }

    [Fact]
    public async Task A_different_purchase_of_the_same_add_on_is_rejected_while_one_is_pending()
    {
        // Inv. 08: solo un add-on que suma por unidad se compra por cantidad.
        var scenario = Scenario(stackable: true);
        await HandleAsync(scenario, quantity: 1);

        var second = await HandleAsync(scenario, quantity: 3);

        Assert.True(second.IsFailure);
        Assert.Equal("AddOn.CheckoutInProgress", second.Error.Code);
        Assert.Equal(1, scenario.Client.CreateCalls);
    }

    [Fact]
    public async Task An_add_on_the_plan_already_includes_never_reaches_the_payment_service()
    {
        var scenario = Scenario(planModules: ["email"]);

        var result = await HandleAsync(scenario, quantity: 1);

        Assert.True(result.IsFailure);
        Assert.Equal("AddOn.AlreadyIncludedInPlan", result.Error.Code);
        Assert.Equal(0, scenario.Client.CreateCalls);
        Assert.Empty(scenario.Intents.Added);
    }

    [Fact]
    public async Task An_add_on_already_active_never_reaches_the_payment_service()
    {
        var scenario = Scenario(alreadyOwned: true);

        var result = await HandleAsync(scenario, quantity: 1);

        Assert.True(result.IsFailure);
        Assert.Equal("AddOn.AlreadyActive", result.Error.Code);
        Assert.Equal(0, scenario.Client.CreateCalls);
    }

    private sealed record Fixture(
        TenantSubscription Subscription,
        SubscriptionPlan Plan,
        AddOnDefinition Definition,
        FakeAddOnPurchaseIntentRepository Intents,
        FakeAddOnCheckoutPaymentClient Client,
        FakeTenantAddOnRepo TenantAddOns
    );

    private static Fixture Scenario(string[]? planModules = null, bool alreadyOwned = false, bool stackable = false)
    {
        var plan = AddOnTestCatalog.PlanWith("starter", planModules ?? ["documents"]);
        var definition = stackable
            ? AddOnTestCatalog.QuotaAddOn("addon.storage.test", allowMultiple: true)
            : AddOnTestCatalog.ModuleAddOn("module-addon-email", "email");
        var subscription = AddOnTestCatalog.ActiveSubscription(TenantId, plan);
        var owned = alreadyOwned ? new[] { AddOnTestCatalog.Owned(TenantId, definition) } : [];

        return new Fixture(
            subscription,
            plan,
            definition,
            new FakeAddOnPurchaseIntentRepository(),
            new FakeAddOnCheckoutPaymentClient(
                Result.Success(
                    new AddOnCheckoutClientResult(
                        Guid.NewGuid(),
                        "https://pay.example/xyz",
                        "cs_123",
                        DateTime.UtcNow.AddHours(24)
                    )
                )
            ),
            new FakeTenantAddOnRepo(owned)
        );
    }

    [Fact]
    public async Task Coming_back_with_another_provider_opens_a_new_add_on_checkout_and_closes_the_old_one()
    {
        var fixture = Scenario();
        var bus = new CapturingMessageBus();

        await HandleAsync(fixture, 1, "PayPal", bus);
        var second = await HandleAsync(fixture, 1, "Stripe", bus);

        Assert.True(second.IsSuccess, second.IsFailure ? second.Error.Code : null);
        Assert.Equal(2, fixture.Intents.Added.Count);
        Assert.Equal(AddOnPurchaseIntentStatus.Cancelled, fixture.Intents.Added[0].Status);
        Assert.Contains(
            bus.Published,
            message => message is TaxVision.Subscription.Application.Common.CancelHostedCheckoutCommand
        );
        // PaymentApp marca el pago reemplazado como cancelado, igual que al cancelar a mano.
        var cancelled = Assert.Single(
            bus.Published.OfType<BuildingBlocks.Messaging.SubscriptionIntegrationEvents.AddOnCheckoutCancelledIntegrationEvent>()
        );
        Assert.Equal(fixture.Intents.Added[0].Id, cancelled.AddOnPurchaseIntentId);
        Assert.Equal(fixture.Intents.Added[0].SaaSPaymentId, cancelled.SaaSPaymentId);
        Assert.Equal("Payment method changed.", cancelled.Reason);
    }

    private static Task<Result<StartAddOnCheckoutResponse>> HandleAsync(
        Fixture fixture,
        int quantity,
        string provider = "Stripe",
        CapturingMessageBus? bus = null
    ) =>
        Start(
            new StartAddOnCheckoutCommand(
                TenantId,
                fixture.Definition.Code.Value,
                quantity,
                AutoRenew: true,
                "owner@acme.test",
                "https://app/ok",
                "https://app/cancel",
                provider,
                provider == "PayPal" ? "Wallet" : "Card",
                Guid.NewGuid()
            ),
            new FakeSubscriptionRepo(fixture.Subscription),
            new FakePlanRepo(fixture.Plan),
            new FakeModuleRepo(AddOnTestCatalog.SellableModule("email")),
            new FakeAddOnDefinitionRepository(fixture.Definition),
            new NoAddOnSettingsRepo(),
            fixture.TenantAddOns,
            fixture.Intents,
            fixture.Client,
            new FakeUnitOfWork(),
            CancellationToken.None,
            bus
        );

    private sealed class NoAddOnSettingsRepo : ISubscriptionTenantSettingsRepository
    {
        public Task<SubscriptionTenantSettings?> GetByTenantIdAsync(Guid tenantId, CancellationToken ct = default) =>
            Task.FromResult<SubscriptionTenantSettings?>(null);

        public Task AddAsync(SubscriptionTenantSettings settings, CancellationToken ct = default) =>
            throw new NotSupportedException();
    }
}
