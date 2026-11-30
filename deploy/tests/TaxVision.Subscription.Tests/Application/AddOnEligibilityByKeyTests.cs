using TaxVision.Subscription.Application.Abstractions;
using TaxVision.Subscription.Application.AddOns;
using TaxVision.Subscription.Application.AddOns.Queries;
using TaxVision.Subscription.Domain.AddOns;
using TaxVision.Subscription.Domain.Plans;
using TaxVision.Subscription.Domain.Settings;
using TaxVision.Subscription.Tests.TestDoubles;
using static TaxVision.Subscription.Tests.TestDoubles.CommercialCatalogFixture;

namespace TaxVision.Subscription.Tests.Application;

/// <summary>
/// F8: un add-on no se ofrece ni se vende si la edición contratada ya concede lo que da (feature en True, cuota
/// ilimitada) o si le falta el módulo que lo usa. La pantalla y la compra dicen lo mismo.
/// </summary>
public sealed class AddOnEligibilityByKeyTests
{
    private static readonly Guid TenantId = Guid.NewGuid();

    [Fact]
    public async Task A_feature_the_edition_already_grants_is_not_offered_nor_sold()
    {
        var enterprise = EditionWith("enterprise", CommercialEditionMatrix.Enterprise, CommercialModules);
        var externalDrive = Published(CommercialAddOnCatalog.ExternalDrive);

        var offered = await AvailableAsync(enterprise, externalDrive);
        var bought = await PurchaseAsync(enterprise, externalDrive);

        Assert.DoesNotContain(offered, addOn => addOn.Code == CommercialAddOnCatalog.ExternalDrive);
        Assert.Equal("AddOn.AlreadyIncludedInPlan", bought.Error.Code);
    }

    [Fact]
    public async Task A_quota_the_edition_has_unlimited_is_not_offered()
    {
        var enterprise = EditionWith("enterprise", CommercialEditionMatrix.Enterprise, CommercialModules);
        var signatures = Published(CommercialAddOnCatalog.SignatureRequests);

        var offered = await AvailableAsync(enterprise, signatures);

        Assert.DoesNotContain(offered, addOn => addOn.Code == CommercialAddOnCatalog.SignatureRequests);
    }

    [Fact]
    public async Task On_pro_the_feature_and_quota_addons_are_offered_with_their_grants()
    {
        var pro = EditionWith("pro", CommercialEditionMatrix.Pro, CommercialModules);
        var externalDrive = Published(CommercialAddOnCatalog.ExternalDrive);
        var signatures = Published(CommercialAddOnCatalog.SignatureRequests);

        var offered = await AvailableAsync(pro, externalDrive, signatures);
        var bought = await PurchaseAsync(pro, externalDrive);

        var drive = Assert.Single(offered, addOn => addOn.Code == CommercialAddOnCatalog.ExternalDrive);
        Assert.Equal("feature", drive.Category);
        Assert.Equal("feature.external_drive", Assert.Single(drive.Grants!).Key);
        var pack = Assert.Single(offered, addOn => addOn.Code == CommercialAddOnCatalog.SignatureRequests);
        Assert.True(pack.AllowsQuantity);
        Assert.True(bought.IsSuccess, bought.IsFailure ? bought.Error.Code : null);
    }

    [Fact]
    public async Task A_quota_addon_needs_the_module_that_uses_it()
    {
        // Starter sin el módulo de correo: el buzón extra no tiene sentido.
        var starter = EditionWith("starter", CommercialEditionMatrix.Starter);
        var mailbox = Published(CommercialAddOnCatalog.Mailbox);
        var recording = Published(CommercialAddOnCatalog.Recording);

        var offered = await AvailableAsync(starter, mailbox, recording);
        var bought = await PurchaseAsync(starter, mailbox);

        Assert.DoesNotContain(offered, addOn => addOn.Code == CommercialAddOnCatalog.Mailbox);
        Assert.DoesNotContain(offered, addOn => addOn.Code == CommercialAddOnCatalog.Recording);
        Assert.Equal("AddOn.PrerequisiteMissing", bought.Error.Code);
    }

    [Fact]
    public void Coverage_is_decided_key_by_key()
    {
        var bundle = Published(CommercialAddOnCatalog.MobileBundle);

        Assert.True(
            bundle.IsCoveredBy(
                new Dictionary<string, string> { ["access.client_mobile"] = "True", ["access.crm_mobile"] = "True" }
            )
        );
        Assert.False(
            bundle.IsCoveredBy(
                new Dictionary<string, string> { ["access.client_mobile"] = "True", ["access.crm_mobile"] = "False" }
            )
        );
        Assert.False(
            Published(CommercialAddOnCatalog.Mailbox)
                .IsCoveredBy(new Dictionary<string, string> { ["email.max_connected_mailboxes"] = "5" })
        );
    }

    private static SubscriptionPlan EditionWith(
        string code,
        IReadOnlyCollection<EntitlementSeed> matrix,
        params string[] modules
    )
    {
        var plan = Plan(code, onSale: true, modules: modules);
        plan.RevisePlatformEntitlements(matrix, Guid.Empty, DateTime.UtcNow);
        return plan;
    }

    private static async Task<IReadOnlyList<AvailableAddOnResponse>> AvailableAsync(
        SubscriptionPlan plan,
        params AddOnDefinition[] addOns
    )
    {
        var result = await GetAvailableAddOnsForTenantHandler.Handle(
            new GetAvailableAddOnsForTenantQuery(TenantId),
            new FakeSubscriptionRepo(ActiveOn(plan)),
            new FakePlanRepo(plan),
            new FakeModuleRepo(Modules()),
            new FakeAddOnDefinitionRepository(addOns),
            CancellationToken.None
        );
        return result.Value;
    }

    private static async Task<BuildingBlocks.Results.Result> PurchaseAsync(SubscriptionPlan plan, AddOnDefinition addOn)
    {
        var eligibility = new AddOnPurchaseEligibility(
            new FakeSubscriptionRepo(ActiveOn(plan)),
            new FakePlanRepo(plan),
            new FakeModuleRepo(Modules()),
            new FakeAddOnDefinitionRepository(addOn),
            new NoSettings(),
            new FakeTenantAddOnRepo()
        );
        var result = await eligibility.EnsurePurchasableAsync(TenantId, addOn.Code.Value, 1, CancellationToken.None);
        return result.IsSuccess
            ? BuildingBlocks.Results.Result.Success()
            : BuildingBlocks.Results.Result.Failure(result.Error);
    }

    private sealed class NoSettings : ISubscriptionTenantSettingsRepository
    {
        public Task<SubscriptionTenantSettings?> GetByTenantIdAsync(Guid tenantId, CancellationToken ct = default) =>
            Task.FromResult<SubscriptionTenantSettings?>(null);

        public Task AddAsync(SubscriptionTenantSettings settings, CancellationToken ct = default) =>
            throw new NotSupportedException();
    }
}
