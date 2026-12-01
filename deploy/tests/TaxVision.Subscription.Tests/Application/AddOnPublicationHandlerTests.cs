using BuildingBlocks.Messaging.SubscriptionIntegrationEvents;
using TaxVision.Subscription.Application.AddOns.Commands.PublishAddOn;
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

    private static AddOnDefinition Draft(string code) =>
        CommercialAddOnCatalog.All.Single(item => item.Code == code).BuildDraft(DateTime.UtcNow).Value;
}
