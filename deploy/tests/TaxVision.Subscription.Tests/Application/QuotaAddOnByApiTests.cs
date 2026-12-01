using System.Globalization;
using BuildingBlocks.Results;
using TaxVision.Subscription.Application.AddOns;
using TaxVision.Subscription.Application.AddOns.Commands.CreateQuotaAddOn;
using TaxVision.Subscription.Application.AddOns.Commands.PublishAddOn;
using TaxVision.Subscription.Application.AddOns.Commands.UpdateAddOnDraft;
using TaxVision.Subscription.Application.AddOns.Queries;
using TaxVision.Subscription.Application.Entitlements;
using TaxVision.Subscription.Domain.AddOns;
using TaxVision.Subscription.Domain.Plans;
using TaxVision.Subscription.Domain.Quotas;
using TaxVision.Subscription.Domain.Subscriptions;
using TaxVision.Subscription.Domain.ValueObjects;
using TaxVision.Subscription.Tests.TestDoubles;
using static TaxVision.Subscription.Tests.TestDoubles.CommercialCatalogFixture;

namespace TaxVision.Subscription.Tests.Application;

/// <summary>
/// Inv. 08 F2/F3 — pruebas de aceptación: el PlatformAdmin crea por API, con precio y cantidad, un add-on de cuota sobre
/// cualquier clave vendible del registro, lo ajusta en borrador y lo publica solo si su servicio lo hace cumplir (D4).
/// </summary>
public sealed class QuotaAddOnByApiTests
{
    private const long Gib = 1024L * 1024 * 1024;
    private const long Tib = 1024L * Gib;
    private static readonly Guid Admin = Guid.NewGuid();

    public static TheoryData<string, string, string, decimal, decimal> SellablePacks() =>
        new()
        {
            { "addon.financial.documents_500", "financial.documents_per_month", "500", 39m, 390m },
            { "addon.storage.20gb", "storage.max_bytes", (20 * Gib).ToString(CultureInfo.InvariantCulture), 15m, 150m },
            {
                "addon.storage.850gb",
                "storage.max_bytes",
                (850 * Gib).ToString(CultureInfo.InvariantCulture),
                199m,
                1990m
            },
            { "addon.calls.minutes_300", "communication.max_monthly_minutes", "300", 12m, 120m },
            { "addon.clients.portal_100", "clients.max_portal_accounts", "100", 15m, 150m },
        };

    [Theory]
    [MemberData(nameof(SellablePacks))]
    public async Task A_pack_on_any_sellable_key_is_created_as_a_draft_and_published_with_its_price_and_quantity(
        string code,
        string key,
        string amount,
        decimal monthly,
        decimal yearly
    )
    {
        var addOns = new FakeAddOnDefinitionRepository();
        var modes = new InMemoryQuotaModes().With(key, QuotaEnforcementState.Enforce);

        var created = await CreateAsync(addOns, Command(code, key, amount, monthly, yearly));
        var draft = await addOns.GetByIdAsync(created.Value);
        Assert.Equal(AddOnDefinitionStatus.Draft, draft!.Status);
        var published = await PublishAsync(addOns, modes, created.Value);

        Assert.True(published.IsSuccess, published.IsFailure ? published.Error.Code : null);
        Assert.Equal(AddOnDefinitionStatus.Published, draft.Status);
        var grant = Assert.Single(draft.Entitlements);
        Assert.Equal((key, amount, AddOnMergeStrategy.Sum), (grant.Key.Value, grant.Value, grant.MergeStrategy));
        Assert.Equal(monthly, draft.ResolveUnitPrice(BillingCycle.Monthly, 1).Value.Amount);
        Assert.Equal(yearly, draft.ResolveUnitPrice(BillingCycle.Yearly, 1).Value.Amount);
        Assert.True(draft.StacksByUnit);
        Assert.Equal(10, draft.MaxQuantityPerPurchase);
        Assert.Equal(("Pack", "Paquete"), (draft.Labels!.EnName, draft.Labels.EsName));
    }

    // D4: la firma está en Measure (o su servicio todavía no avisó): el paquete se crea y no se publica.
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Signatures_400_is_created_but_not_published_while_signatures_are_only_measured(bool announced)
    {
        var addOns = new FakeAddOnDefinitionRepository();
        var modes = new InMemoryQuotaModes();
        if (announced)
            modes.With("signature.requests_per_period", QuotaEnforcementState.Measure);

        var created = await CreateAsync(
            addOns,
            Command("addon.signature.requests_400", "signature.requests_per_period", "400", 49m, 490m)
        );
        var published = await PublishAsync(addOns, modes, created.Value);

        Assert.True(created.IsSuccess, created.IsFailure ? created.Error.Code : null);
        Assert.Equal("AddOn.QuotaNotEnforced", published.Error.Code);
        Assert.Equal(announced ? "Measure" : "Unknown", published.Error.Params!["mode"]);
        Assert.Equal(AddOnDefinitionStatus.Draft, (await addOns.GetByIdAsync(created.Value))!.Status);

        modes.With("signature.requests_per_period", QuotaEnforcementState.Enforce);
        Assert.True((await PublishAsync(addOns, modes, created.Value)).IsSuccess);
    }

    // D5: dos paquetes de 850 GB sobre el plan pasan el máximo técnico (1 TiB): la foto lo recorta sin romper.
    [Fact]
    public async Task Two_850_gb_packs_are_capped_at_the_storage_technical_maximum()
    {
        var addOns = new FakeAddOnDefinitionRepository();
        var created = await CreateAsync(
            addOns,
            Command(
                "addon.storage.850gb",
                "storage.max_bytes",
                (850 * Gib).ToString(CultureInfo.InvariantCulture),
                199m,
                1990m
            )
        );
        await PublishAsync(
            addOns,
            new InMemoryQuotaModes().With("storage.max_bytes", QuotaEnforcementState.Enforce),
            created.Value
        );
        var definition = (await addOns.GetByIdAsync(created.Value))!;
        var plan = Plan("enterprise", onSale: true);
        var subscription = ActiveOn(plan);
        var bought = TenantAddOn
            .Purchase(
                subscription.TenantId,
                definition,
                2,
                Money.Create(199m, "USD").Value,
                BillingCycle.Monthly,
                true,
                Guid.Empty,
                DateTime.UtcNow
            )
            .Value;

        var snapshot = await EntitlementSnapshotBuilder.BuildAsync(
            subscription.TenantId,
            new FakeSubscriptionRepo(subscription),
            new FakePlanRepo(plan),
            new FakeModuleRepo(Modules()),
            new FakeSeatRepo(),
            new FakeTenantAddOnRepo([bought]),
            addOns,
            new FakeEntitlementOverrideRepo(),
            new FakeSnapshotRepo(),
            CancellationToken.None
        );

        Assert.Equal(
            Tib.ToString(CultureInfo.InvariantCulture),
            snapshot.Value.Entries.Single(entry => entry.Key.Value == "storage.max_bytes").Value
        );
    }

    [Theory]
    [InlineData("storage.unknown_key", null, "1", "Entitlement.UnknownKey")]
    [InlineData("invitations.max_pending", null, "5", "AddOn.KeyIsNotSold")]
    [InlineData("communication.max_meeting_minutes", null, "30", "AddOn.KeyIsNotSold")]
    [InlineData("feature.external_drive", null, "1", "AddOn.KeyIsAFeature")]
    [InlineData("storage.max_bytes", "Max", "1024", "AddOn.MergeStrategyMismatch")]
    [InlineData("financial.documents_per_month", "Sum", "0", "AddOn.InvalidGrantAmount")]
    [InlineData("financial.documents_per_month", "Sum", "20000", "AddOn.GrantAboveTechnicalMaximum")]
    public async Task The_key_and_its_rule_are_checked_against_the_registry(
        string key,
        string? strategy,
        string amount,
        string expectedError
    )
    {
        var addOns = new FakeAddOnDefinitionRepository();

        var created = await CreateAsync(
            addOns,
            Command("addon.test.pack", key, amount, 5m, 50m) with
            {
                MergeStrategy = strategy,
            }
        );

        Assert.Equal(expectedError, created.Error.Code);
        Assert.Empty(await addOns.GetAllAsync());
    }

    [Fact]
    public async Task The_value_type_must_be_the_registry_one()
    {
        var created = await CreateAsync(
            new FakeAddOnDefinitionRepository(),
            Command("addon.test.pack", "storage.max_bytes", "1024", 5m, 50m) with
            {
                ValueType = "Int",
            }
        );

        Assert.Equal("AddOn.ValueTypeMismatch", created.Error.Code);
    }

    // D3: un borrador se ajusta entero; publicado, lo que concede ya no cambia.
    [Fact]
    public async Task A_draft_is_edited_and_a_published_addon_is_not()
    {
        var addOns = new FakeAddOnDefinitionRepository();
        var created = await CreateAsync(
            addOns,
            Command("addon.calls.minutes", "communication.max_monthly_minutes", "300", 12m, 120m)
        );

        var edited = await UpdateAsync(addOns, created.Value, grantAmount: "500", max: 5, sortOrder: 7);
        var draft = (await addOns.GetByIdAsync(created.Value))!;
        Assert.True(edited.IsSuccess, edited.IsFailure ? edited.Error.Code : null);
        Assert.Equal(
            ("500", 5, 7, "calls", "module.meetings"),
            (
                draft.Entitlements.Single().Value,
                draft.MaxQuantityPerPurchase,
                draft.SortOrder,
                draft.DisplayCategory,
                draft.Prerequisites.AllOf.Single()
            )
        );

        await PublishAsync(
            addOns,
            new InMemoryQuotaModes().With("communication.max_monthly_minutes", QuotaEnforcementState.Enforce),
            created.Value
        );
        var afterPublish = await UpdateAsync(addOns, created.Value, grantAmount: "900", max: 5, sortOrder: 7);

        Assert.Equal("AddOnDefinition.NotDraft", afterPublish.Error.Code);
        Assert.Equal("500", draft.Entitlements.Single().Value);
    }

    [Fact]
    public async Task Buying_more_than_the_maximum_per_purchase_is_rejected()
    {
        var addOns = new FakeAddOnDefinitionRepository();
        var created = await CreateAsync(
            addOns,
            Command("addon.calls.minutes", "communication.max_monthly_minutes", "300", 12m, 120m)
        );
        var definition = (await addOns.GetByIdAsync(created.Value))!;

        Assert.True(definition.EnsureQuantityAllowed(10).IsSuccess);
        var above = definition.EnsureQuantityAllowed(11);

        Assert.Equal("AddOn.QuantityAboveMaximum", above.Error.Code);
        Assert.Equal(10, above.Error.Params!["max"]);
    }

    // Lo que lee un frontend para pintar cualquier add-on: unidad, clase y textos de la clave, grupo y orden.
    [Fact]
    public async Task The_admin_list_carries_what_a_frontend_needs_to_paint_any_addon()
    {
        var addOns = new FakeAddOnDefinitionRepository();
        await CreateAsync(addOns, Command("addon.clients.portal_100", "clients.max_portal_accounts", "100", 15m, 150m));

        var listed = await ListAddOnDefinitionsHandler.Handle(
            new ListAddOnDefinitionsQuery(),
            addOns,
            new FakeModuleRepo(Modules()),
            CancellationToken.None
        );

        var item = Assert.Single(listed.Value);
        var capability = Assert.Single(item.Grants).Capability!;
        Assert.Equal(("Capacity", "client"), (capability.Kind, capability.Unit));
        Assert.Equal("Clients with access", capability.Labels.En.Name);
        Assert.Equal("Clientes con acceso", capability.Labels.Es.Name);
        Assert.Equal(("clients", 10, 3), (item.DisplayCategory, item.MaxQuantityPerPurchase, item.SortOrder));
    }

    private static CreateQuotaAddOnCommand Command(
        string code,
        string key,
        string amount,
        decimal monthly,
        decimal yearly
    ) =>
        new(
            code,
            "Pack",
            "A pack.",
            key,
            null,
            amount,
            null,
            null,
            monthly,
            yearly,
            Admin,
            AllowMultipleInstances: true,
            MaxQuantityPerPurchase: 10,
            DisplayCategory: key.Split('.')[0],
            SortOrder: 3,
            EsName: "Paquete",
            EsDescription: "Un paquete."
        );

    private static Task<Result<Guid>> CreateAsync(
        FakeAddOnDefinitionRepository addOns,
        CreateQuotaAddOnCommand command
    ) =>
        CreateQuotaAddOnHandler.Handle(
            command,
            addOns,
            new FakeUnitOfWork(),
            new InMemoryCatalogAuditLog(),
            new FakeCorrelationContext(),
            new CapturingMessageBus(),
            CancellationToken.None
        );

    private static Task<Result> PublishAsync(FakeAddOnDefinitionRepository addOns, InMemoryQuotaModes modes, Guid id) =>
        PublishAddOnHandler.Handle(
            new PublishAddOnCommand(id, "Approved by the owner", Admin),
            addOns,
            modes,
            new FakeUnitOfWork(),
            new InMemoryCatalogAuditLog(),
            new FakeCorrelationContext(),
            new CapturingMessageBus(),
            CancellationToken.None
        );

    private static Task<Result> UpdateAsync(
        FakeAddOnDefinitionRepository addOns,
        Guid id,
        string grantAmount,
        int max,
        int sortOrder
    ) =>
        UpdateAddOnDraftHandler.Handle(
            new UpdateAddOnDraftCommand(
                id,
                true,
                max,
                null,
                ["module.meetings"],
                null,
                "calls",
                sortOrder,
                null,
                grantAmount,
                Admin
            ),
            addOns,
            new FakeUnitOfWork(),
            new InMemoryCatalogAuditLog(),
            new FakeCorrelationContext(),
            new CapturingMessageBus(),
            CancellationToken.None
        );
}
