using TaxVision.Subscription.Application.Abstractions;
using TaxVision.Subscription.Application.AddOns;
using TaxVision.Subscription.Application.AddOns.Queries;
using TaxVision.Subscription.Application.Subscriptions.Queries;
using TaxVision.Subscription.Domain.AddOns;
using TaxVision.Subscription.Domain.Plans;
using TaxVision.Subscription.Domain.Settings;
using TaxVision.Subscription.Domain.Subscriptions;
using TaxVision.Subscription.Domain.ValueObjects;
using TaxVision.Subscription.Tests.TestDoubles;
using static TaxVision.Subscription.Tests.TestDoubles.CommercialCatalogFixture;

namespace TaxVision.Subscription.Tests.Application;

/// <summary>
/// Con una capacidad en pausa: lo que solo da eso sale de la tienda y del landing, el paquete sigue a la venta con esa
/// parte "Coming soon", nadie lo compra por el otro camino y la oficina ve "Paused by TaxOffix" en su suscripción.
/// </summary>
public sealed class AddOnCapabilityPauseSaleTests
{
    private const string CrmMobileKey = "access.crm_mobile";
    private static readonly Guid TenantId = Guid.NewGuid();

    private static readonly AddOnDefinition Crm = Published(CommercialAddOnCatalog.CrmMobile);
    private static readonly AddOnDefinition Client = Published(CommercialAddOnCatalog.ClientMobile);
    private static readonly AddOnDefinition Bundle = Published(CommercialAddOnCatalog.MobileBundle);

    [Fact]
    public async Task The_store_hides_a_paused_add_on_and_shows_the_paused_part_of_the_bundle_as_coming_soon()
    {
        var store = await StoreAsync(Edition(CommercialEditionMatrix.Starter), Paused(CrmMobileKey));

        Assert.DoesNotContain(store, addOn => addOn.Code == CommercialAddOnCatalog.CrmMobile);
        Assert.Equal(
            [CrmMobileKey],
            store.Single(addOn => addOn.Code == CommercialAddOnCatalog.MobileBundle).ComingSoonKeys
        );
        Assert.Empty(store.Single(addOn => addOn.Code == CommercialAddOnCatalog.ClientMobile).ComingSoonKeys ?? []);
    }

    [Fact]
    public async Task The_store_hides_a_module_add_on_whose_module_is_paused()
    {
        var store = await StoreAsync(Edition(CommercialEditionMatrix.Starter), Paused("module.email"));

        Assert.DoesNotContain(store, addOn => addOn.Modules.Contains("email"));
        Assert.Contains(store, addOn => addOn.Modules.Contains("meetings"));
    }

    [Fact]
    public async Task Without_pauses_the_store_is_the_same_as_before()
    {
        var store = await StoreAsync(Edition(CommercialEditionMatrix.Starter), new InMemoryCapabilityAvailability());

        Assert.Contains(store, addOn => addOn.Code == CommercialAddOnCatalog.CrmMobile);
        Assert.All(store, addOn => Assert.Empty(addOn.ComingSoonKeys ?? []));
    }

    [Fact]
    public async Task The_landing_hides_a_paused_add_on_and_marks_the_paused_part_of_the_bundle()
    {
        var result = await GetPublicAddOnsHandler.Handle(
            new GetPublicAddOnsQuery(),
            new InMemoryPlanRepo(Edition(CommercialEditionMatrix.Starter)),
            new FakeModuleRepo(Modules()),
            new FakeAddOnDefinitionRepository(Crm, Client, Bundle),
            Paused(CrmMobileKey),
            CancellationToken.None
        );

        Assert.DoesNotContain(result.Value, addOn => addOn.Code == CommercialAddOnCatalog.CrmMobile);
        Assert.Equal(
            [CrmMobileKey],
            result.Value.Single(addOn => addOn.Code == CommercialAddOnCatalog.MobileBundle).ComingSoonKeys
        );
    }

    [Fact]
    public async Task A_paused_add_on_cannot_be_bought_by_any_path()
    {
        var result = await PurchaseAsync(CommercialAddOnCatalog.CrmMobile, Paused(CrmMobileKey));

        Assert.Equal("AddOn.ComingSoon", result.Error.Code);
    }

    [Fact]
    public async Task The_bundle_can_still_be_bought_while_one_part_is_paused()
    {
        var result = await PurchaseAsync(CommercialAddOnCatalog.MobileBundle, Paused(CrmMobileKey));

        Assert.True(result.IsSuccess, result.IsFailure ? result.Error.Code : null);
    }

    [Fact]
    public async Task A_paused_add_on_still_counts_as_owned_so_nothing_is_charged_twice()
    {
        var pausedCrm = Owned(Crm, paused: true);

        var again = await PurchaseAsync(
            CommercialAddOnCatalog.CrmMobile,
            new InMemoryCapabilityAvailability(),
            pausedCrm
        );
        var bundle = await PurchaseAsync(CommercialAddOnCatalog.MobileBundle, Paused(CrmMobileKey), pausedCrm);

        Assert.Equal("AddOn.AlreadyActive", again.Error.Code);
        Assert.Equal("AddOn.MutexGroupConflict", bundle.Error.Code);
    }

    [Fact]
    public async Task The_account_shows_the_owned_paused_add_on_as_paused_and_hides_the_one_not_owned()
    {
        var pausedCrm = Owned(Crm, paused: true);

        var account = await AccountAsync(Edition(CommercialEditionMatrix.Starter), Paused(CrmMobileKey), pausedCrm);
        var notOwned = await AccountAsync(Edition(CommercialEditionMatrix.Starter), Paused(CrmMobileKey));

        var crm = account.AddOns.Single(addOn => addOn.Code == CommercialAddOnCatalog.CrmMobile);
        Assert.Equal(AddOnEligibility.Paused, crm.Eligibility);
        Assert.Equal(pausedCrm.Id, crm.TenantAddOnId);
        Assert.NotNull(crm.PausedAtUtc);
        Assert.DoesNotContain(notOwned.AddOns, addOn => addOn.Code == CommercialAddOnCatalog.CrmMobile);
        Assert.Equal(
            [CrmMobileKey],
            notOwned.AddOns.Single(addOn => addOn.Code == CommercialAddOnCatalog.MobileBundle).ComingSoonKeys
        );
    }

    [Fact]
    public async Task Enterprise_is_told_which_capability_of_its_plan_is_paused()
    {
        var account = await AccountAsync(Edition(CommercialEditionMatrix.Enterprise), Paused(CrmMobileKey));
        var starter = await AccountAsync(Edition(CommercialEditionMatrix.Starter), Paused(CrmMobileKey));

        var paused = Assert.Single(account.PausedCapabilities ?? []);
        Assert.Equal(CrmMobileKey, paused.Key);
        Assert.False(string.IsNullOrWhiteSpace(paused.NameEn));
        Assert.False(string.IsNullOrWhiteSpace(paused.NameEs));
        Assert.Empty(starter.PausedCapabilities ?? []);
    }

    private static InMemoryCapabilityAvailability Paused(params string[] keys) =>
        InMemoryCapabilityAvailability.WithPaused(keys);

    private static SubscriptionPlan Edition(IReadOnlyCollection<EntitlementSeed> matrix)
    {
        var plan = Plan("edition", onSale: true);
        plan.RevisePlatformEntitlements(matrix, Guid.Empty, DateTime.UtcNow);
        return plan;
    }

    private static TenantAddOn Owned(AddOnDefinition definition, bool paused)
    {
        var addOn = TenantAddOn
            .Purchase(
                TenantId,
                definition,
                1,
                Money.Create(15m, "USD").Value,
                BillingCycle.Monthly,
                true,
                Guid.Empty,
                DateTime.UtcNow.AddDays(-5)
            )
            .Value;
        if (paused)
            addOn.Pause(Guid.Empty, DateTime.UtcNow.AddDays(-1));
        return addOn;
    }

    private static async Task<IReadOnlyList<AvailableAddOnResponse>> StoreAsync(
        SubscriptionPlan plan,
        InMemoryCapabilityAvailability capabilities
    )
    {
        var result = await GetAvailableAddOnsForTenantHandler.Handle(
            new GetAvailableAddOnsForTenantQuery(TenantId),
            new FakeSubscriptionRepo(ActiveOn(plan)),
            new FakePlanRepo(plan),
            new FakeModuleRepo(Modules()),
            new FakeAddOnDefinitionRepository(Crm, Client, Bundle),
            new FakeTenantAddOnRepo(),
            new FakeEntitlementOverrideRepo(),
            capabilities,
            CancellationToken.None
        );
        Assert.True(result.IsSuccess, result.IsFailure ? result.Error.Code : null);
        return result.Value;
    }

    private static async Task<BuildingBlocks.Results.Result> PurchaseAsync(
        string code,
        InMemoryCapabilityAvailability capabilities,
        params TenantAddOn[] owned
    )
    {
        var plan = Edition(CommercialEditionMatrix.Starter);
        var eligibility = new AddOnPurchaseEligibility(
            new FakeSubscriptionRepo(ActiveOn(plan)),
            new FakePlanRepo(plan),
            new FakeModuleRepo(Modules()),
            new FakeAddOnDefinitionRepository(Crm, Client, Bundle),
            new NoSettings(),
            new FakeTenantAddOnRepo(owned),
            new FakeEntitlementOverrideRepo(),
            capabilities
        );
        var result = await eligibility.EnsurePurchasableAsync(TenantId, code, 1, CancellationToken.None);
        return result.IsSuccess
            ? BuildingBlocks.Results.Result.Success()
            : BuildingBlocks.Results.Result.Failure(result.Error);
    }

    private static async Task<AccountSubscriptionResponse> AccountAsync(
        SubscriptionPlan plan,
        InMemoryCapabilityAvailability capabilities,
        params TenantAddOn[] owned
    )
    {
        var result = await GetAccountSubscriptionHandler.Handle(
            new GetAccountSubscriptionQuery(TenantId),
            new FakeSubscriptionRepo(ActiveOn(plan)),
            new FakePlanRepo(plan),
            new FakeModuleRepo(Modules()),
            new CapturingSeatRepo(),
            new FakeAddOnDefinitionRepository(Crm, Client, Bundle),
            new FakeTenantAddOnRepo(owned),
            new FakeSeatPurchaseIntentRepository(),
            new FakeAddOnPurchaseIntentRepository(),
            new FakeEntitlementOverrideRepo(),
            capabilities,
            CancellationToken.None
        );
        Assert.True(result.IsSuccess, result.IsFailure ? result.Error.Code : null);
        return result.Value;
    }

    private sealed class NoSettings : ISubscriptionTenantSettingsRepository
    {
        public Task<SubscriptionTenantSettings?> GetByTenantIdAsync(Guid tenantId, CancellationToken ct = default) =>
            Task.FromResult<SubscriptionTenantSettings?>(null);

        public Task AddAsync(SubscriptionTenantSettings settings, CancellationToken ct = default) =>
            throw new NotSupportedException();
    }
}
