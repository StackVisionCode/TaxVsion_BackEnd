using BuildingBlocks.Messaging.SubscriptionIntegrationEvents;
using Microsoft.Extensions.Logging.Abstractions;
using TaxVision.Subscription.Application.Catalog.Capabilities;
using TaxVision.Subscription.Application.Entitlements.Commands.RecalculateEntitlements;
using TaxVision.Subscription.Domain.AddOns;
using TaxVision.Subscription.Domain.Subscriptions;
using TaxVision.Subscription.Domain.ValueObjects;
using TaxVision.Subscription.Tests.TestDoubles;

namespace TaxVision.Subscription.Tests.Application;

public sealed class CapabilityPauseSyncTests
{
    private const string CrmMobile = "access.crm_mobile";
    private const string ClientMobile = "access.client_mobile";
    private static readonly Guid TenantId = Guid.NewGuid();

    [Fact]
    public async Task The_sync_sends_one_message_per_office_and_continues_with_the_next_page()
    {
        var tenants = Enumerable.Range(0, SyncCapabilityPauseHandler.PageSize + 1).Select(_ => Guid.NewGuid()).ToList();
        var bus = new CapturingMessageBus();

        var first = await SyncCapabilityPauseHandler.Handle(
            new SyncCapabilityPauseCommand(),
            new RecalculateEntitlementsForPlanHandlerTests.FakeSubscriptionRepository(tenants),
            bus,
            CancellationToken.None
        );

        Assert.Equal(SyncCapabilityPauseHandler.PageSize, first);
        Assert.Equal(
            SyncCapabilityPauseHandler.PageSize,
            bus.Published.OfType<SyncTenantCapabilityPauseCommand>().Count()
        );
        var next = Assert.Single(bus.Published.OfType<SyncCapabilityPauseCommand>());
        Assert.Equal(tenants.Order().ElementAt(SyncCapabilityPauseHandler.PageSize - 1), next.AfterTenantId);
    }

    [Fact]
    public async Task The_last_page_does_not_ask_for_another()
    {
        var bus = new CapturingMessageBus();

        await SyncCapabilityPauseHandler.Handle(
            new SyncCapabilityPauseCommand(),
            new RecalculateEntitlementsForPlanHandlerTests.FakeSubscriptionRepository([Guid.NewGuid()]),
            bus,
            CancellationToken.None
        );

        Assert.Single(bus.Published.OfType<SyncTenantCapabilityPauseCommand>());
        Assert.Empty(bus.Published.OfType<SyncCapabilityPauseCommand>());
    }

    [Fact]
    public async Task An_add_on_that_only_gives_a_paused_capability_is_paused_and_stops_charging()
    {
        var crm = Feature("addon.access.crm_mobile", CrmMobile);
        var addOn = Purchase(crm);
        addOn.BeginRenewal("renewal-key", addOn.CurrentPeriodEndUtc.AddMonths(1), Guid.Empty, DateTime.UtcNow);
        var bus = new CapturingMessageBus();

        var result = await Sync(InMemoryCapabilityAvailability.WithPaused(CrmMobile), [crm], [addOn], bus);

        Assert.True(result.IsSuccess, result.IsFailure ? result.Error.Code : null);
        Assert.Equal(AddOnStatus.Paused, addOn.Status);
        var superseded = Assert.Single(bus.Published.OfType<RenewalChargesSupersededIntegrationEvent>());
        Assert.Equal(["renewal-key"], superseded.IdempotencyKeys);
        Assert.Contains(bus.Published.OfType<RecalculateEntitlementsCommand>(), c => c.TenantId == TenantId);
    }

    [Fact]
    public async Task A_bundle_with_one_paused_part_keeps_running_and_charging()
    {
        var bundle = Feature("addon.access.mobile_bundle", ClientMobile, CrmMobile);
        var addOn = Purchase(bundle);
        var bus = new CapturingMessageBus();

        await Sync(InMemoryCapabilityAvailability.WithPaused(CrmMobile), [bundle], [addOn], bus);

        Assert.Equal(AddOnStatus.Active, addOn.Status);
        Assert.Empty(bus.Published.OfType<RenewalChargesSupersededIntegrationEvent>());
        Assert.Single(bus.Published.OfType<RecalculateEntitlementsCommand>());
    }

    [Fact]
    public async Task When_the_capability_comes_back_the_add_on_resumes_with_its_date_moved()
    {
        var crm = Feature("addon.access.crm_mobile", CrmMobile);
        var addOn = Purchase(crm);
        var paidUntil = addOn.CurrentPeriodEndUtc;
        var pausedAt = DateTime.UtcNow.AddDays(-20);
        addOn.Pause(Guid.Empty, pausedAt);

        await Sync(new InMemoryCapabilityAvailability(), [crm], [addOn], new CapturingMessageBus());

        Assert.Equal(AddOnStatus.Active, addOn.Status);
        Assert.InRange(addOn.CurrentPeriodEndUtc, paidUntil.AddDays(19.9), paidUntil.AddDays(20.1));
    }

    [Fact]
    public async Task When_the_office_ended_its_subscription_the_paused_add_on_is_cancelled_instead()
    {
        var crm = Feature("addon.access.crm_mobile", CrmMobile);
        var addOn = Purchase(crm);
        addOn.Pause(Guid.Empty, DateTime.UtcNow.AddDays(-5));
        var subscription = Subscription();
        subscription.CancelImmediately("Closed the office", Guid.Empty, DateTime.UtcNow);

        await Sync(new InMemoryCapabilityAvailability(), [crm], [addOn], new CapturingMessageBus(), subscription);

        Assert.Equal(AddOnStatus.Cancelled, addOn.Status);
    }

    [Fact]
    public async Task Nothing_changes_and_nothing_is_saved_when_no_add_on_is_affected()
    {
        var client = Feature("addon.access.client_mobile", ClientMobile);
        var addOn = Purchase(client);
        var unitOfWork = new FakeUnitOfWork();
        var bus = new CapturingMessageBus();

        await Sync(
            InMemoryCapabilityAvailability.WithPaused(CrmMobile),
            [client],
            [addOn],
            bus,
            unitOfWork: unitOfWork
        );

        Assert.Equal(AddOnStatus.Active, addOn.Status);
        Assert.Equal(0, unitOfWork.SaveChangesCallCount);
        // La capacidad puede venir del plan o de una excepción: el recálculo se pide igual.
        Assert.Single(bus.Published.OfType<RecalculateEntitlementsCommand>());
    }

    private static Task<BuildingBlocks.Results.Result> Sync(
        InMemoryCapabilityAvailability capabilities,
        AddOnDefinition[] definitions,
        TenantAddOn[] addOns,
        CapturingMessageBus bus,
        TenantSubscription? subscription = null,
        FakeUnitOfWork? unitOfWork = null
    ) =>
        SyncTenantCapabilityPauseHandler.Handle(
            new SyncTenantCapabilityPauseCommand(TenantId),
            capabilities,
            new FakeSubscriptionRepo(subscription ?? Subscription()),
            new FakeTenantAddOnRepo(addOns),
            new FakeAddOnDefinitionRepository(definitions),
            unitOfWork ?? new FakeUnitOfWork(),
            bus,
            NullLogger<SyncTenantCapabilityPauseCommand>.Instance,
            CancellationToken.None
        );

    private static TenantSubscription Subscription() =>
        TestSubscriptions.Active(TenantId, DateTime.UtcNow.AddDays(-10), DateTime.UtcNow.AddDays(20));

    private static TenantAddOn Purchase(AddOnDefinition definition) =>
        TenantAddOn
            .Purchase(
                TenantId,
                definition,
                quantity: 1,
                Money.Create(15m, "USD").Value,
                BillingCycle.Monthly,
                autoRenew: true,
                Guid.Empty,
                DateTime.UtcNow.AddDays(-10)
            )
            .Value;

    private static AddOnDefinition Feature(string code, params string[] keys)
    {
        var definition = AddOnDefinition
            .Create(
                AddOnCode.Create(code).Value,
                code,
                "desc",
                "feature",
                allowMultipleInstances: false,
                [BillingCycle.Monthly],
                Guid.Empty,
                DateTime.UtcNow
            )
            .Value;
        foreach (var key in keys)
            definition.AddFeature(AddOnFeature.Create(definition.Id, EntitlementKey.Create(key).Value, true).Value);
        return definition;
    }
}
