using TaxVision.Subscription.Application.Catalog.Revisions;
using TaxVision.Subscription.Application.Subscriptions.Queries;
using TaxVision.Subscription.Domain.AddOns;
using TaxVision.Subscription.Domain.Entitlements;
using TaxVision.Subscription.Domain.Plans;
using TaxVision.Subscription.Domain.ValueObjects;
using TaxVision.Subscription.Tests.TestDoubles;
using static TaxVision.Subscription.Tests.TestDoubles.CommercialCatalogFixture;

namespace TaxVision.Subscription.Tests.Application;

/// <summary>
/// Inv. 08 F4 (D2, D9): clientes con acceso. Enterprise 1,000 (valor de plataforma, no ilimitado), Pro 500 y Starter 150
/// con sus oficinas movidas; el paquete +100 ($15/$150) se crea, se publica y se vende con portal o app del cliente.
/// </summary>
public sealed class ClientPortalAccountsRevisionTests
{
    private const string Key = "clients.max_portal_accounts";

    [Fact]
    public void Enterprise_gets_one_thousand_from_the_platform_value()
    {
        var enterprise = Plan("enterprise", onSale: true);

        Assert.Equal("1000", Values(enterprise.GetPublishedVersion()!)[Key]);
    }

    [Fact]
    public async Task Pro_and_starter_get_their_limit_their_offices_get_notice_and_the_pack_is_published()
    {
        var (pro, starter) = (Plan("pro"), Plan("starter"));
        var (proOffice, starterOffice) = (ActiveOn(pro), ActiveOn(starter));
        var (proBefore, starterBefore) = (proOffice.PlanVersionId, starterOffice.PlanVersionId);
        var addOns = new FakeAddOnDefinitionRepository();
        var migrations = new InMemorySubscriberMigrationRepo();

        var result = await ApplyAsync(
            new ClientPortalAccountsRevision(),
            [pro, starter],
            [proOffice, starterOffice],
            addOns: addOns,
            migrations: migrations
        );

        Assert.True(result.IsSuccess, result.IsFailure ? result.Error.Message : null);
        Assert.Equal("500", Value(pro.GetPublishedVersion()!, Key));
        Assert.Equal("150", Value(starter.GetPublishedVersion()!, Key));
        // PW-03: un tope nuevo donde no lo había es peor; cada oficina pasa en su renovación, con 30 días de aviso.
        Assert.Equal((proBefore, starterBefore), (proOffice.PlanVersionId, starterOffice.PlanVersionId));
        Assert.Equal(
            [pro.GetPublishedVersion()!.Id, starter.GetPublishedVersion()!.Id],
            migrations.Migrations.Select(migration => migration.ToVersionId)
        );

        var pack = Assert.Single(await addOns.GetPublishedAsync());
        Assert.Equal(CommercialAddOnCatalog.ClientAccounts, pack.Code.Value);
        var grant = Assert.Single(pack.Entitlements);
        Assert.Equal((Key, "100", AddOnMergeStrategy.Sum), (grant.Key.Value, grant.Value, grant.MergeStrategy));
        Assert.Equal(15m, pack.ResolveUnitPrice(BillingCycle.Monthly, 1).Value.Amount);
        Assert.Equal(150m, pack.ResolveUnitPrice(BillingCycle.Yearly, 1).Value.Amount);
        Assert.True(pack.StacksByUnit);
        Assert.Equal(["access.client_portal", "access.client_mobile"], pack.Prerequisites.AnyOf);
        Assert.Equal(
            ("Clients with access +100", "Clientes con acceso +100"),
            (pack.Labels!.EnName, pack.Labels.EsName)
        );
    }

    [Fact]
    public async Task A_rerun_changes_nothing()
    {
        var pro = Plan("pro");
        var addOns = new FakeAddOnDefinitionRepository();
        await ApplyAsync(new ClientPortalAccountsRevision(), [pro], addOns: addOns);
        var edition = pro.GetPublishedVersion()!.Id;

        var again = await ApplyAsync(new ClientPortalAccountsRevision(), [pro], addOns: addOns);

        Assert.Contains("pro: already current", again.Value);
        Assert.Contains("created 0", again.Value);
        Assert.Equal(edition, pro.GetPublishedVersion()!.Id);
    }

    // Requisito en datos con «al menos una»: con la app del cliente basta aunque no tenga el portal.
    [Theory]
    [InlineData(true, false, AddOnEligibility.Available)]
    [InlineData(false, true, AddOnEligibility.Available)]
    [InlineData(false, false, AddOnEligibility.Blocked)]
    public async Task The_pack_needs_the_portal_or_the_client_app(bool portal, bool app, string expected)
    {
        var plan = Plan("starter", onSale: true, modules: CommercialModules);
        plan.RevisePlatformEntitlements(
            [
                .. CommercialEditionMatrix.Starter.Where(seed =>
                    seed.Key is not ("access.client_portal" or "access.client_mobile")
                ),
                new("access.client_portal", EntitlementValueType.Bool, portal.ToString()),
                new("access.client_mobile", EntitlementValueType.Bool, app.ToString()),
            ],
            Guid.Empty,
            DateTime.UtcNow
        );
        var pack = Published(CommercialAddOnCatalog.ClientAccounts);

        var account = await GetAccountSubscriptionHandler.Handle(
            new GetAccountSubscriptionQuery(Guid.NewGuid()),
            new FakeSubscriptionRepo(ActiveOn(plan)),
            new FakePlanRepo(plan),
            new FakeModuleRepo(Modules()),
            new CapturingSeatRepo(),
            new FakeAddOnDefinitionRepository(pack),
            new FakeTenantAddOnRepo(),
            new FakeSeatPurchaseIntentRepository(),
            new FakeAddOnPurchaseIntentRepository(),
            new FakeEntitlementOverrideRepo(),
            new InMemoryCapabilityAvailability(),
            CancellationToken.None
        );

        Assert.Equal(expected, account.Value.AddOns.Single(addOn => addOn.Code == pack.Code.Value).Eligibility);
    }
}
