using TaxVision.Subscription.Application.AddOns;
using TaxVision.Subscription.Application.AddOns.Queries;
using TaxVision.Subscription.Application.Subscriptions.Queries;
using TaxVision.Subscription.Domain.AddOns;
using TaxVision.Subscription.Domain.Entitlements;
using TaxVision.Subscription.Domain.Plans;
using TaxVision.Subscription.Domain.Settings;
using TaxVision.Subscription.Domain.ValueObjects;
using TaxVision.Subscription.Tests.TestDoubles;
using static TaxVision.Subscription.Tests.TestDoubles.CommercialCatalogFixture;

namespace TaxVision.Subscription.Tests.Application;

/// <summary>
/// Lo que concede un add-on activo cuenta para la elegibilidad: si la oficina tiene el requisito de un add-on por otro
/// add-on activo (no por la edición), ese add-on se ofrece y se puede comprar en la landing, en el CRM y en la compra.
/// </summary>
public sealed class ActiveAddOnPrerequisiteTests
{
    private static readonly Guid TenantId = Guid.NewGuid();

    [Fact]
    public async Task Ai_documents_are_offered_on_starter_with_the_financial_insights_addon_active()
    {
        var starter = Starter();
        var module = ModuleShadow("financial_insights");
        var aiDocuments = Published(CommercialAddOnCatalog.AiDocuments);
        var owned = new[] { Active(module) };

        var landing = await LandingAsync(starter, owned, new FakeEntitlementOverrideRepo(), module, aiDocuments);
        var crm = await CrmAsync(starter, owned, new FakeEntitlementOverrideRepo(), module, aiDocuments);
        var bought = await PurchaseAsync(starter, owned, new FakeEntitlementOverrideRepo(), aiDocuments, module);

        Assert.Equal(AddOnEligibility.Available, Eligibility(landing, CommercialAddOnCatalog.AiDocuments));
        Assert.Contains(crm, addOn => addOn.Code == CommercialAddOnCatalog.AiDocuments);
        Assert.True(bought.IsSuccess, bought.IsFailure ? bought.Error.Code : null);
    }

    [Fact]
    public async Task Every_prerequisite_an_active_addon_grants_unlocks_its_addon_everywhere()
    {
        var granters = Granters();
        var cases = 0;
        foreach (var addOn in CommercialAddOnCatalog.All.Select(item => Published(item.Code)))
        foreach (var required in Prerequisites(addOn))
        foreach (var granter in granters.Where(g => g.Code.Value != addOn.Code.Value && Grants(g, required)))
        {
            cases++;
            var starter = Starter();
            // El resto de requisitos lo da una excepción; el que se prueba, solo el add-on activo.
            var overrides = OverridesFor(Prerequisites(addOn).Where(key => key != required));
            var owned = new[] { Active(granter) };
            var label = $"{addOn.Code.Value} via {granter.Code.Value} ({required})";

            var landing = await LandingAsync(starter, owned, overrides, granter, addOn);
            var crm = await CrmAsync(starter, owned, overrides, granter, addOn);
            var bought = await PurchaseAsync(starter, owned, overrides, addOn, granter);

            Assert.True(Eligibility(landing, addOn.Code.Value) == AddOnEligibility.Available, label);
            Assert.True(crm.Any(item => item.Code == addOn.Code.Value), label);
            Assert.True(bought.IsSuccess, $"{label}: {(bought.IsFailure ? bought.Error.Code : null)}");
        }

        // Correo, reuniones (grabación y transcripción) y Financial Insights, como mínimo.
        Assert.True(cases >= 4, $"only {cases} cases");
    }

    [Fact]
    public async Task The_client_app_is_included_while_the_mileage_addon_that_grants_it_is_active()
    {
        var starter = Starter();
        var mileage = ModuleShadow("mileage");
        mileage.GrantFeatureAlso(EntitlementKey.Create("access.client_mobile").Value, Guid.Empty, DateTime.UtcNow);
        var clientApp = Published(CommercialAddOnCatalog.ClientMobile);
        var owned = new[] { Active(mileage) };

        var landing = await LandingAsync(starter, owned, new FakeEntitlementOverrideRepo(), mileage, clientApp);
        var crm = await CrmAsync(starter, owned, new FakeEntitlementOverrideRepo(), mileage, clientApp);
        var bought = await PurchaseAsync(starter, owned, new FakeEntitlementOverrideRepo(), clientApp, mileage);

        Assert.Equal(AddOnEligibility.Included, Eligibility(landing, CommercialAddOnCatalog.ClientMobile));
        Assert.DoesNotContain(crm, addOn => addOn.Code == CommercialAddOnCatalog.ClientMobile);
        Assert.Equal("AddOn.AlreadyIncludedInPlan", bought.Error.Code);
    }

    private static SubscriptionPlan Starter()
    {
        var plan = Plan("starter", onSale: true);
        plan.RevisePlatformEntitlements(CommercialEditionMatrix.Starter, Guid.Empty, DateTime.UtcNow);
        return plan;
    }

    // Add-ons que pueden conceder un requisito: los comerciales y los de módulo.
    private static AddOnDefinition[] Granters() =>
        [
            .. CommercialAddOnCatalog.All.Select(item => Published(item.Code)),
            .. Modules().Where(module => module.IsSellableAsAddon).Select(module => ModuleShadow(module.Code)),
        ];

    private static IEnumerable<string> Prerequisites(AddOnDefinition addOn) =>
        addOn.Entitlements.SelectMany(e => AddOnPrerequisites.RequiredFor(e.Key.Value)).Distinct();

    private static bool Grants(AddOnDefinition addOn, string key) =>
        addOn.Features.Any(f => f.Enabled && f.FeatureKey.Value == key)
        || addOn.Entitlements.Any(e =>
            e.MergeStrategy == AddOnMergeStrategy.Or && e.Key.Value == key && bool.TryParse(e.Value, out var on) && on
        );

    private static FakeEntitlementOverrideRepo OverridesFor(IEnumerable<string> keys) =>
        new([
            .. keys.Select(key =>
                TenantEntitlementOverride
                    .Grant(
                        TenantId,
                        EntitlementKey.Create(key).Value,
                        EntitlementValueType.Bool,
                        true.ToString(),
                        "Granted for the test",
                        null,
                        Guid.Empty,
                        DateTime.UtcNow
                    )
                    .Value
            ),
        ]);

    private static TenantAddOn Active(AddOnDefinition definition) =>
        TenantAddOn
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

    private static string Eligibility(AccountSubscriptionResponse account, string code) =>
        account.AddOns.Single(addOn => addOn.Code == code).Eligibility;

    private static async Task<AccountSubscriptionResponse> LandingAsync(
        SubscriptionPlan plan,
        TenantAddOn[] owned,
        FakeEntitlementOverrideRepo overrides,
        params AddOnDefinition[] definitions
    )
    {
        var result = await GetAccountSubscriptionHandler.Handle(
            new GetAccountSubscriptionQuery(TenantId),
            new FakeSubscriptionRepo(ActiveOn(plan)),
            new FakePlanRepo(plan),
            new FakeModuleRepo(Modules()),
            new CapturingSeatRepo(),
            new FakeAddOnDefinitionRepository(definitions),
            new FakeTenantAddOnRepo(owned),
            new FakeSeatPurchaseIntentRepository(),
            new FakeAddOnPurchaseIntentRepository(),
            overrides,
            new InMemoryCapabilityAvailability(),
            CancellationToken.None
        );
        return result.Value;
    }

    private static async Task<IReadOnlyList<AvailableAddOnResponse>> CrmAsync(
        SubscriptionPlan plan,
        TenantAddOn[] owned,
        FakeEntitlementOverrideRepo overrides,
        params AddOnDefinition[] definitions
    )
    {
        var result = await GetAvailableAddOnsForTenantHandler.Handle(
            new GetAvailableAddOnsForTenantQuery(TenantId),
            new FakeSubscriptionRepo(ActiveOn(plan)),
            new FakePlanRepo(plan),
            new FakeModuleRepo(Modules()),
            new FakeAddOnDefinitionRepository(definitions),
            new FakeTenantAddOnRepo(owned),
            overrides,
            new InMemoryCapabilityAvailability(),
            CancellationToken.None
        );
        return result.Value;
    }

    private static async Task<BuildingBlocks.Results.Result> PurchaseAsync(
        SubscriptionPlan plan,
        TenantAddOn[] owned,
        FakeEntitlementOverrideRepo overrides,
        AddOnDefinition addOn,
        params AddOnDefinition[] others
    )
    {
        var eligibility = new AddOnPurchaseEligibility(
            new FakeSubscriptionRepo(ActiveOn(plan)),
            new FakePlanRepo(plan),
            new FakeModuleRepo(Modules()),
            new FakeAddOnDefinitionRepository([addOn, .. others]),
            new NoSettings(),
            new FakeTenantAddOnRepo(owned),
            overrides,
            new InMemoryCapabilityAvailability()
        );
        var result = await eligibility.EnsurePurchasableAsync(TenantId, addOn.Code.Value, 1, CancellationToken.None);
        return result.IsSuccess
            ? BuildingBlocks.Results.Result.Success()
            : BuildingBlocks.Results.Result.Failure(result.Error);
    }

    private sealed class NoSettings
        : TaxVision.Subscription.Application.Abstractions.ISubscriptionTenantSettingsRepository
    {
        public Task<SubscriptionTenantSettings?> GetByTenantIdAsync(Guid tenantId, CancellationToken ct = default) =>
            Task.FromResult<SubscriptionTenantSettings?>(null);

        public Task AddAsync(SubscriptionTenantSettings settings, CancellationToken ct = default) =>
            throw new NotSupportedException();
    }
}
