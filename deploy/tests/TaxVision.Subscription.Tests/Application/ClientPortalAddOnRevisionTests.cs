using TaxVision.Subscription.Application.Catalog.Revisions;
using TaxVision.Subscription.Application.Common;
using TaxVision.Subscription.Application.Subscriptions.Queries;
using TaxVision.Subscription.Application.Subscriptions.Renewals;
using TaxVision.Subscription.Domain.AddOns;
using TaxVision.Subscription.Domain.Plans;
using TaxVision.Subscription.Domain.ValueObjects;
using TaxVision.Subscription.Tests.TestDoubles;
using static TaxVision.Subscription.Tests.TestDoubles.CommercialCatalogFixture;

namespace TaxVision.Subscription.Tests.Application;

/// <summary>
/// Decisión del dueño (2026-11-30): Starter ya no trae el portal web del cliente, así que se vende como add-on de
/// feature a $15/mes o $150/año. Su revisión lo crea y lo publica solo a él; Pro y Enterprise lo traen incluido.
/// </summary>
public sealed class ClientPortalAddOnRevisionTests
{
    private static readonly Guid TenantId = Guid.NewGuid();

    [Fact]
    public async Task The_client_portal_addon_is_created_and_published_with_its_price_and_texts()
    {
        var addOns = new FakeAddOnDefinitionRepository();

        var result = await ApplyAsync(new ClientPortalAddOnRevision(), [], addOns: addOns);

        Assert.True(result.IsSuccess, result.IsFailure ? result.Error.Message : null);
        var portal = Assert.Single(await addOns.GetPublishedAsync());
        Assert.Equal(
            (CommercialAddOnCatalog.ClientPortal, "feature", false, (string?)null),
            (portal.Code.Value, portal.Category, portal.AllowMultipleInstances, portal.MutexGroup)
        );
        var grant = Assert.Single(portal.Entitlements);
        Assert.Equal(
            ("access.client_portal", "True", AddOnMergeStrategy.Or),
            (grant.Key.Value, grant.Value, grant.MergeStrategy)
        );
        Assert.Equal(15m, portal.ResolveUnitPrice(BillingCycle.Monthly, 1).Value.Amount);
        Assert.Equal(150m, portal.ResolveUnitPrice(BillingCycle.Yearly, 1).Value.Amount);
        Assert.Equal(
            (
                "Client web portal",
                "Your clients can use the web portal.",
                "Portal web del cliente",
                "Tus clientes pueden usar el portal web."
            ),
            (portal.Labels!.EnName, portal.Labels.EnDescription, portal.Labels.EsName, portal.Labels.EsDescription)
        );
    }

    [Fact]
    public async Task A_rerun_creates_nothing_and_the_earlier_revision_does_not_create_it()
    {
        var addOns = new FakeAddOnDefinitionRepository();

        await ApplyAsync(new CommercialAddOnsRevision(), [], addOns: addOns);
        Assert.Null(await addOns.GetByCodeAsync(CommercialAddOnCatalog.ClientPortal));
        await ApplyAsync(new ClientPortalAddOnRevision(), [], addOns: addOns);
        var again = await ApplyAsync(new ClientPortalAddOnRevision(), [], addOns: addOns);

        Assert.Contains("created 0", again.Value);
        // El paquete de clientes con acceso (Inv. 08) lo crea su propia revisión.
        Assert.Equal(
            CommercialAddOnCatalog.FirstRelease.Count + CommercialAddOnCatalog.ClientPortalRelease.Count,
            (await addOns.GetAllAsync()).Count
        );
    }

    [Fact]
    public async Task It_is_offered_on_starter_and_included_on_pro_and_enterprise()
    {
        var portal = Published(CommercialAddOnCatalog.ClientPortal);

        Assert.Equal(AddOnEligibility.Available, await EligibilityAsync(Edition("starter"), portal));
        Assert.Equal(AddOnEligibility.Included, await EligibilityAsync(Edition("pro"), portal));
        Assert.Equal(AddOnEligibility.Included, await EligibilityAsync(Edition("enterprise"), portal));
    }

    [Fact]
    public void The_receipt_line_carries_its_english_and_spanish_names()
    {
        var portal = Published(CommercialAddOnCatalog.ClientPortal);

        // Igual que la compra y el checkout: nombre del catálogo y su nombre en español.
        var line = PurchaseChargeLine.For(
            RenewalBundle.AddOnTarget,
            portal.Name,
            portal.Name,
            1,
            1500,
            null,
            BillingCycle.Monthly,
            DateTime.UtcNow,
            DateTime.UtcNow.AddDays(30),
            portal.Labels?.EsName
        );

        Assert.Equal(("Client web portal", "Portal web del cliente"), (line.Detail, line.DetailEs));
        Assert.Equal("Your clients can use the web portal.", portal.Description);
    }

    private static SubscriptionPlan Edition(string code)
    {
        var plan = Plan(code, onSale: true, modules: CommercialModules);
        var matrix = code switch
        {
            "starter" => CommercialEditionMatrix.Starter,
            "pro" => CommercialEditionMatrix.Pro,
            _ => CommercialEditionMatrix.Enterprise,
        };
        plan.RevisePlatformEntitlements(matrix, Guid.Empty, DateTime.UtcNow);
        return plan;
    }

    private static async Task<string> EligibilityAsync(SubscriptionPlan plan, AddOnDefinition portal)
    {
        var result = await GetAccountSubscriptionHandler.Handle(
            new GetAccountSubscriptionQuery(TenantId),
            new FakeSubscriptionRepo(ActiveOn(plan)),
            new FakePlanRepo(plan),
            new FakeModuleRepo(Modules()),
            new CapturingSeatRepo(),
            new FakeAddOnDefinitionRepository(portal),
            new FakeTenantAddOnRepo(),
            new FakeSeatPurchaseIntentRepository(),
            new FakeAddOnPurchaseIntentRepository(),
            new FakeEntitlementOverrideRepo(),
            new InMemoryCapabilityAvailability(),
            CancellationToken.None
        );
        return result.Value.AddOns.Single(addOn => addOn.Code == portal.Code.Value).Eligibility;
    }
}
