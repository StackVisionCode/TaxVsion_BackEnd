using BuildingBlocks.Messaging.SubscriptionIntegrationEvents;
using TaxVision.Subscription.Application.Catalog.Capabilities;
using TaxVision.Subscription.Application.Platform;
using TaxVision.Subscription.Domain.Catalog;
using TaxVision.Subscription.Tests.TestDoubles;

namespace TaxVision.Subscription.Tests.Application;

public sealed class CapabilityPauseHandlerTests
{
    private const string CrmMobile = "access.crm_mobile";
    private const string Reason = "The CRM mobile app is not finished";

    [Fact]
    public void Pausable_capabilities_are_features_and_commercial_modules_only()
    {
        var wallet = Module.Create("wallet", "Wallet", "Wallet module").Value;
        wallet.MarkAsCommercial();
        var customers = Module.Create("customers", "Customers", "Customers module").Value;

        var keys = CapabilityCatalog.Pausable([wallet, customers]).Select(capability => capability.Key).ToList();

        Assert.Contains(CrmMobile, keys);
        Assert.Contains("feature.external_drive", keys);
        Assert.Contains("module.wallet", keys);
        Assert.DoesNotContain("module.customers", keys);
        Assert.DoesNotContain("signature.requests_per_period", keys);
    }

    [Fact]
    public async Task Pausing_records_the_change_and_starts_the_sync_of_every_office()
    {
        var capabilities = new InMemoryCapabilityAvailability();
        var audit = new InMemoryCatalogAuditLog();
        var bus = new CapturingMessageBus();
        var unitOfWork = new FakeUnitOfWork();

        var result = await PauseCapabilityHandler.Handle(
            new PauseCapabilityCommand(CrmMobile, Reason, OperatorStamps.OperatorId, OperatorStamps.Operator),
            capabilities,
            new FakeModuleRepo(),
            unitOfWork,
            audit,
            new FakeCorrelationContext(),
            bus,
            CancellationToken.None
        );

        Assert.True(result.IsSuccess, result.IsFailure ? result.Error.Code : null);
        var stored = Assert.Single(capabilities.Stored);
        Assert.True(stored.IsPaused);
        Assert.Equal(1, unitOfWork.SaveChangesCallCount);

        var entry = Assert.Single(audit.Entries);
        Assert.Equal(("capability.paused", "Capability", stored.Id), (entry.Action, entry.EntityType, entry.EntityId));
        Assert.Equal(Reason, entry.Reason);

        var operatorAudit = OperatorStamps.SingleAudit(bus.Published);
        Assert.Equal(SubscriptionOperatorAudit.CatalogAction("capability.paused"), operatorAudit.Action);
        Assert.Contains(bus.Published.OfType<CatalogChangedIntegrationEvent>(), e => e.EntityCode == CrmMobile);
        Assert.Contains(bus.Published.OfType<SyncCapabilityPauseCommand>(), c => c.AfterTenantId == Guid.Empty);
    }

    [Fact]
    public async Task Pausing_needs_a_reason()
    {
        var result = await Pause(new InMemoryCapabilityAvailability(), CrmMobile, reason: " ");

        Assert.Equal("Catalog.ReasonRequired", result.Error.Code);
    }

    [Fact]
    public async Task Only_a_feature_or_commercial_module_can_be_paused()
    {
        var result = await Pause(new InMemoryCapabilityAvailability(), "signature.requests_per_period");

        Assert.Equal(CapabilityCatalog.NotPausableCode, result.Error.Code);
    }

    [Fact]
    public async Task A_paused_capability_cannot_be_paused_again()
    {
        var capabilities = InMemoryCapabilityAvailability.WithPaused(CrmMobile);

        var result = await Pause(capabilities, CrmMobile);

        Assert.Equal(CapabilityAvailability.AlreadyPausedCode, result.Error.Code);
    }

    [Fact]
    public async Task Resuming_records_the_change_and_starts_the_sync()
    {
        var capabilities = InMemoryCapabilityAvailability.WithPaused(CrmMobile);
        var audit = new InMemoryCatalogAuditLog();
        var bus = new CapturingMessageBus();

        var result = await ResumeCapabilityHandler.Handle(
            new ResumeCapabilityCommand(CrmMobile, "Released", OperatorStamps.OperatorId, OperatorStamps.Operator),
            capabilities,
            new FakeUnitOfWork(),
            audit,
            new FakeCorrelationContext(),
            bus,
            CancellationToken.None
        );

        Assert.True(result.IsSuccess, result.IsFailure ? result.Error.Code : null);
        Assert.False(capabilities.Stored[0].IsPaused);
        Assert.Equal("capability.resumed", Assert.Single(audit.Entries).Action);
        Assert.Equal(
            SubscriptionOperatorAudit.CatalogAction("capability.resumed"),
            OperatorStamps.SingleAudit(bus.Published).Action
        );
        Assert.Single(bus.Published.OfType<SyncCapabilityPauseCommand>());
    }

    [Fact]
    public async Task A_capability_that_was_never_paused_cannot_be_resumed()
    {
        var result = await ResumeCapabilityHandler.Handle(
            new ResumeCapabilityCommand(CrmMobile, "Released", OperatorStamps.OperatorId),
            new InMemoryCapabilityAvailability(),
            new FakeUnitOfWork(),
            new InMemoryCatalogAuditLog(),
            new FakeCorrelationContext(),
            new CapturingMessageBus(),
            CancellationToken.None
        );

        Assert.Equal(CapabilityAvailability.NotPausedCode, result.Error.Code);
    }

    private static Task<BuildingBlocks.Results.Result> Pause(
        InMemoryCapabilityAvailability capabilities,
        string key,
        string reason = Reason
    ) =>
        PauseCapabilityHandler.Handle(
            new PauseCapabilityCommand(key, reason, OperatorStamps.OperatorId),
            capabilities,
            new FakeModuleRepo(),
            new FakeUnitOfWork(),
            new InMemoryCatalogAuditLog(),
            new FakeCorrelationContext(),
            new CapturingMessageBus(),
            CancellationToken.None
        );
}
