using TaxVision.Subscription.Application.Entitlements;
using TaxVision.Subscription.Application.Entitlements.Queries;
using TaxVision.Subscription.Domain.AddOns;
using TaxVision.Subscription.Domain.Entitlements;
using TaxVision.Subscription.Domain.Plans;
using TaxVision.Subscription.Domain.Subscriptions;
using TaxVision.Subscription.Domain.ValueObjects;
using TaxVision.Subscription.Tests.TestDoubles;
using static TaxVision.Subscription.Tests.TestDoubles.CommercialCatalogFixture;

namespace TaxVision.Subscription.Tests.Application;

/// <summary>
/// F11 (COM-012): por oficina y por clave, de dónde sale cada valor (plataforma, edición, excepción, add-ons) y cuál es
/// el efectivo. El valor efectivo coincide siempre con el de la foto: se calcula con las mismas reglas.
/// </summary>
public sealed class GetEffectiveConfigurationHandlerTests
{
    [Fact]
    public async Task Every_layer_is_explained_and_the_commercial_value_matches_the_snapshot()
    {
        var pro = Plan("pro", modules: ["meetings"]);
        pro.RevisePlatformEntitlements(CommercialEditionMatrix.Pro, Guid.Empty, DateTime.UtcNow);
        var office = ActiveOn(pro);
        var expires = DateTime.UtcNow.AddDays(20);
        var exception = TenantEntitlementOverride
            .Grant(
                office.TenantId,
                Key("signature.requests_per_period"),
                EntitlementValueType.Int,
                "400",
                "Tax season",
                expires,
                Guid.NewGuid(),
                DateTime.UtcNow
            )
            .Value;
        var pack = Published(CommercialAddOnCatalog.SignatureRequests);
        var drive = Published(CommercialAddOnCatalog.ExternalDrive);
        var owned = new[] { Owned(office, pack), Owned(office, drive) };
        var fakes = Fakes(office, pro, owned, [pack, drive], exception);

        var configuration = (await HandleAsync(office, fakes)).Value;
        var snapshot = (await BuildSnapshotAsync(office, fakes)).Entries.ToDictionary(e => e.Key.Value, e => e.Value);

        foreach (var entry in configuration.Entries)
            Assert.Equal(snapshot[entry.Key], entry.CommercialValue);

        var signatures = configuration.Entries.Single(e => e.Key == "signature.requests_per_period");
        Assert.Equal("unlimited", signatures.PlatformDefault);
        Assert.Equal("250", signatures.PlanValue);
        Assert.Equal(
            ("400", "Tax season", expires),
            (signatures.Override!.Value, signatures.Override.Reason, signatures.Override.ExpiresAtUtc)
        );
        Assert.Equal(
            ("addon.signature.requests", "50", "Sum"),
            (
                signatures.AddOns.Single().Code,
                signatures.AddOns.Single().Amount,
                signatures.AddOns.Single().MergeStrategy
            )
        );
        Assert.Equal("450", signatures.CommercialValue);
        Assert.Equal("Override", signatures.Source);

        var external = configuration.Entries.Single(e => e.Key == "feature.external_drive");
        Assert.Equal(("False", "True", "AddOn"), (external.PlanValue, external.CommercialValue, external.Source));

        var seats = configuration.Entries.Single(e => e.Key == "seats.max");
        Assert.Equal(500, seats.TechnicalMax);
        Assert.Null(seats.PlatformDefault);
        Assert.Equal(configuration.PlanVersionNumber, pro.GetPublishedVersion()!.VersionNumber);
    }

    [Fact]
    public async Task A_key_the_edition_does_not_define_comes_from_the_platform()
    {
        var plan = Plan("enterprise");
        var office = ActiveOn(plan);
        var fakes = Fakes(office, plan, [], []);

        var configuration = (await HandleAsync(office, fakes)).Value;

        var entry = configuration.Entries.Single(e => e.Key == "access.crm_mobile");
        Assert.Equal("True", entry.PlatformDefault);
        Assert.Equal("Plan", entry.Source);
        Assert.Contains(configuration.Entries, e => e.Key == "module.meetings" || e.Key == "module.customers");
    }

    [Fact]
    public async Task Each_key_carries_its_names_data_type_and_owner_so_the_console_never_shows_a_raw_key()
    {
        var plan = Plan("enterprise");
        var office = ActiveOn(plan);
        var fakes = Fakes(office, plan, [], []);

        var entries = (await HandleAsync(office, fakes)).Value.Entries.ToDictionary(e => e.Key);

        var seats = entries["seats.max"].Capability!;
        Assert.Equal(("Int", "Auth"), (seats.DataType, seats.OwnerContext));
        Assert.Equal(("Staff seats", "Asientos del equipo"), (seats.Labels.En.Name, seats.Labels.Es.Name));
        Assert.Equal("Bool", entries["access.crm_mobile"].Capability!.DataType);

        // Los módulos toman nombre y descripción del catálogo de módulos.
        var customers = entries["module.customers"].Capability!;
        Assert.Equal(("Bool", "Subscription"), (customers.DataType, customers.OwnerContext));
        Assert.Equal(("Customers", "Customer directory."), (customers.Labels.En.Name, customers.Labels.En.Description));
    }

    [Fact]
    public async Task The_billing_hold_and_its_release_are_shown()
    {
        var plan = Plan("enterprise");
        var office = ActiveOn(plan);
        var fakes = Fakes(office, plan, [], []);
        var heldAt = DateTime.UtcNow;
        office.ApplyTenantStatus(tenantIsActive: false, tenantVersion: 2, heldAt);

        var held = (await HandleAsync(office, fakes)).Value;

        Assert.Equal(heldAt, held.BillingHeldAtUtc);
        Assert.Null(held.BillingHoldReleasedAtUtc);

        office.ApplyTenantStatus(tenantIsActive: true, tenantVersion: 3, heldAt.AddDays(1));
        var released = (await HandleAsync(office, fakes)).Value;

        Assert.Null(released.BillingHeldAtUtc);
        Assert.Equal(heldAt.AddDays(1), released.BillingHoldReleasedAtUtc);
    }

    private sealed record FakeSet(
        FakeSubscriptionRepo Subscriptions,
        InMemoryPlanRepo Plans,
        FakeModuleRepo Modules,
        FakeTenantAddOnRepo TenantAddOns,
        FakeAddOnDefinitionRepository Definitions,
        FakeEntitlementOverrideRepo Overrides
    );

    private static FakeSet Fakes(
        TenantSubscription office,
        SubscriptionPlan plan,
        TenantAddOn[] owned,
        AddOnDefinition[] definitions,
        params TenantEntitlementOverride[] overrides
    ) =>
        new(
            new FakeSubscriptionRepo(office),
            new InMemoryPlanRepo(plan),
            new FakeModuleRepo(Modules()),
            new FakeTenantAddOnRepo(owned),
            new FakeAddOnDefinitionRepository(definitions),
            new FakeEntitlementOverrideRepo(overrides)
        );

    private static Task<BuildingBlocks.Results.Result<EffectiveConfigurationResponse>> HandleAsync(
        TenantSubscription office,
        FakeSet fakes
    ) =>
        GetEffectiveConfigurationHandler.Handle(
            new GetEffectiveConfigurationQuery(office.TenantId),
            fakes.Subscriptions,
            fakes.Plans,
            fakes.Modules,
            new FakeSeatRepo(),
            fakes.TenantAddOns,
            fakes.Definitions,
            fakes.Overrides,
            new FakeSnapshotRepo(),
            new InMemoryCapabilityAvailability(),
            new InMemoryQuotaModes(),
            new FakeUnitOfWork(),
            new CapturingMessageBus(),
            CancellationToken.None
        );

    private static async Task<TenantEntitlementSnapshot> BuildSnapshotAsync(TenantSubscription office, FakeSet fakes) =>
        (
            await EntitlementSnapshotBuilder.BuildAsync(
                office.TenantId,
                fakes.Subscriptions,
                fakes.Plans,
                fakes.Modules,
                new FakeSeatRepo(),
                fakes.TenantAddOns,
                fakes.Definitions,
                fakes.Overrides,
                new FakeSnapshotRepo(),
                CancellationToken.None
            )
        ).Value;

    private static TenantAddOn Owned(TenantSubscription office, AddOnDefinition definition) =>
        PricedHoldings.AddOn(definition, 10m, BillingCycle.Monthly, DateTime.UtcNow, office.TenantId);

    private static EntitlementKey Key(string key) => EntitlementKey.Create(key).Value;
}
