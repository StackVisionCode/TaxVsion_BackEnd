using BuildingBlocks.Messaging.SubscriptionIntegrationEvents;
using BuildingBlocks.Results;
using TaxVision.Subscription.Application.AddOns.Commands.PublishAddOn;
using TaxVision.Subscription.Application.AddOns.Commands.ReturnAddOnToSale;
using TaxVision.Subscription.Application.AddOns.Commands.WithdrawAddOn;
using TaxVision.Subscription.Application.AddOns.Queries;
using TaxVision.Subscription.Domain.AddOns;
using TaxVision.Subscription.Domain.ValueObjects;
using TaxVision.Subscription.Tests.TestDoubles;

namespace TaxVision.Subscription.Tests.Application;

/// <summary>
/// Corrección del dueño (2026-11-30): los add-ons nuevos se activan por base desde PlatformAdmin, sin desplegar.
/// Publicar y retirar exigen motivo, quedan en la auditoría y avisan al catálogo después de guardar. Retirar solo deja
/// de venderlo: lo comprado sigue.
/// </summary>
public sealed class AddOnPublicationHandlerTests
{
    [Fact]
    public async Task Publishing_a_draft_puts_it_on_sale_with_its_first_price_edition()
    {
        var draft = Draft(CommercialAddOnCatalog.ExternalDrive);
        var (audit, bus, unitOfWork) = (new InMemoryCatalogAuditLog(), new CapturingMessageBus(), new FakeUnitOfWork());

        var result = await PublishAddOnHandler.Handle(
            new PublishAddOnCommand(draft.Id, "Matrix approved", Guid.NewGuid()),
            new FakeAddOnDefinitionRepository(draft),
            new InMemoryQuotaModes(),
            unitOfWork,
            audit,
            new FakeCorrelationContext(),
            bus,
            CancellationToken.None
        );

        Assert.True(result.IsSuccess, result.IsFailure ? result.Error.Code : null);
        Assert.Equal(AddOnDefinitionStatus.Published, draft.Status);
        Assert.Equal(1, draft.PriceVersion);
        Assert.Equal("Matrix approved", Assert.Single(audit.Entries).Reason);
        Assert.Equal(1, unitOfWork.SaveChangesCallCount);
        Assert.Equal(
            "addon.published",
            Assert.Single(bus.Published.OfType<CatalogChangedIntegrationEvent>()).ChangeKind
        );
    }

    [Fact]
    public async Task Publishing_needs_a_reason()
    {
        var draft = Draft(CommercialAddOnCatalog.ExternalDrive);

        var result = await PublishAddOnHandler.Handle(
            new PublishAddOnCommand(draft.Id, " ", Guid.NewGuid()),
            new FakeAddOnDefinitionRepository(draft),
            new InMemoryQuotaModes(),
            new FakeUnitOfWork(),
            new InMemoryCatalogAuditLog(),
            new FakeCorrelationContext(),
            new CapturingMessageBus(),
            CancellationToken.None
        );

        Assert.Equal("Catalog.ReasonRequired", result.Error.Code);
        Assert.Equal(AddOnDefinitionStatus.Draft, draft.Status);
    }

    [Fact]
    public async Task Withdrawing_stops_the_sale_and_keeps_what_offices_bought()
    {
        var published = CommercialCatalogFixture.Published(CommercialAddOnCatalog.ExternalDrive);
        var owned = PricedHoldings.AddOn(published, 9m, BillingCycle.Monthly, DateTime.UtcNow);
        var bus = new CapturingMessageBus();

        var result = await WithdrawAddOnHandler.Handle(
            new WithdrawAddOnCommand(published.Id, "Not selling it for now", Guid.NewGuid()),
            new FakeAddOnDefinitionRepository(published),
            new FakeUnitOfWork(),
            new InMemoryCatalogAuditLog(),
            new FakeCorrelationContext(),
            bus,
            CancellationToken.None
        );

        Assert.True(result.IsSuccess);
        Assert.Equal(AddOnDefinitionStatus.Deprecated, published.Status);
        Assert.Equal(AddOnStatus.Active, owned.Status);
        Assert.Equal(
            "addon.withdrawn",
            Assert.Single(bus.Published.OfType<CatalogChangedIntegrationEvent>()).ChangeKind
        );
    }

    [Fact]
    public async Task Returning_to_sale_publishes_it_again_with_the_price_it_had()
    {
        var withdrawn = Withdrawn(CommercialAddOnCatalog.ExternalDrive);
        var priceVersion = withdrawn.PriceVersion;
        var (audit, bus, unitOfWork) = (new InMemoryCatalogAuditLog(), new CapturingMessageBus(), new FakeUnitOfWork());

        var result = await ReturnAsync(withdrawn, "Selling it again", audit, bus, unitOfWork);

        Assert.True(result.IsSuccess, result.IsFailure ? result.Error.Code : null);
        Assert.Equal(AddOnDefinitionStatus.Published, withdrawn.Status);
        Assert.Equal(priceVersion, withdrawn.PriceVersion);
        Assert.Equal("Selling it again", Assert.Single(audit.Entries).Reason);
        Assert.Equal(1, unitOfWork.SaveChangesCallCount);
        Assert.Equal(
            "addon.returned_to_sale",
            Assert.Single(bus.Published.OfType<CatalogChangedIntegrationEvent>()).ChangeKind
        );
    }

    [Fact]
    public async Task Returning_to_sale_needs_a_reason()
    {
        var withdrawn = Withdrawn(CommercialAddOnCatalog.ExternalDrive);

        var result = await ReturnAsync(withdrawn, " ");

        Assert.Equal("Catalog.ReasonRequired", result.Error.Code);
        Assert.Equal(AddOnDefinitionStatus.Deprecated, withdrawn.Status);
    }

    [Fact]
    public async Task Only_a_withdrawn_addon_returns_to_sale()
    {
        var draft = Draft(CommercialAddOnCatalog.ExternalDrive);
        var bus = new CapturingMessageBus();

        var result = await ReturnAsync(draft, "reason", bus: bus);

        Assert.Equal("AddOnDefinition.InvalidTransition", result.Error.Code);
        Assert.Equal(AddOnDefinitionStatus.Draft, draft.Status);
        Assert.Empty(bus.Published);
    }

    [Fact]
    public async Task A_quota_addon_that_is_not_enforced_does_not_return_to_sale()
    {
        var withdrawn = Withdrawn(CommercialAddOnCatalog.SignatureRequests);

        var result = await ReturnAsync(withdrawn, "reason");

        Assert.Equal("AddOn.QuotaNotEnforced", result.Error.Code);
        Assert.Equal(AddOnDefinitionStatus.Deprecated, withdrawn.Status);
    }

    [Fact]
    public async Task A_module_addon_does_not_return_to_sale_from_here()
    {
        var result = await ReturnAsync(CommercialCatalogFixture.ModuleShadow("mileage"), "reason");

        Assert.Equal("Module.ManagedByCatalog", result.Error.Code);
    }

    [Fact]
    public async Task The_withdrawal_preview_counts_the_offices_that_have_it()
    {
        var published = CommercialCatalogFixture.Published(CommercialAddOnCatalog.SignatureRequests);
        var holdings = new FakePriceHoldingsAcrossTenants();
        var tenant = Guid.NewGuid();
        holdings.AddOns.Add(
            PricedHoldings.AddOn(published, 10m, BillingCycle.Monthly, DateTime.UtcNow, tenant, quantity: 2)
        );
        holdings.AddOns.Add(PricedHoldings.AddOn(published, 10m, BillingCycle.Monthly, DateTime.UtcNow, tenant));
        holdings.AddOns.Add(PricedHoldings.AddOn(published, 10m, BillingCycle.Monthly, DateTime.UtcNow));

        var preview = await PreviewAddOnWithdrawalHandler.Handle(
            new PreviewAddOnWithdrawalQuery(published.Id),
            new FakeAddOnDefinitionRepository(published),
            holdings,
            CancellationToken.None
        );

        Assert.Equal((2, 4), (preview.Value.Offices, preview.Value.Units));
        Assert.False(preview.Value.CutsAccess);
    }

    [Fact]
    public async Task A_module_addon_is_published_by_the_module_catalog_not_here()
    {
        var shadow = CommercialCatalogFixture.ModuleShadow("mileage");

        var result = await WithdrawAddOnHandler.Handle(
            new WithdrawAddOnCommand(shadow.Id, "reason", Guid.NewGuid()),
            new FakeAddOnDefinitionRepository(shadow),
            new FakeUnitOfWork(),
            new InMemoryCatalogAuditLog(),
            new FakeCorrelationContext(),
            new CapturingMessageBus(),
            CancellationToken.None
        );

        Assert.Equal("Module.ManagedByCatalog", result.Error.Code);
    }

    private static Task<Result> ReturnAsync(
        AddOnDefinition definition,
        string reason,
        InMemoryCatalogAuditLog? audit = null,
        CapturingMessageBus? bus = null,
        FakeUnitOfWork? unitOfWork = null
    ) =>
        ReturnAddOnToSaleHandler.Handle(
            new ReturnAddOnToSaleCommand(definition.Id, reason, Guid.NewGuid()),
            new FakeAddOnDefinitionRepository(definition),
            new InMemoryQuotaModes(),
            unitOfWork ?? new FakeUnitOfWork(),
            audit ?? new InMemoryCatalogAuditLog(),
            new FakeCorrelationContext(),
            bus ?? new CapturingMessageBus(),
            CancellationToken.None
        );

    private static AddOnDefinition Withdrawn(string code)
    {
        var definition = CommercialCatalogFixture.Published(code);
        Assert.True(definition.Deprecate(Guid.NewGuid(), DateTime.UtcNow).IsSuccess);
        return definition;
    }

    private static AddOnDefinition Draft(string code) =>
        CommercialAddOnCatalog.All.Single(item => item.Code == code).BuildDraft(DateTime.UtcNow).Value;
}
