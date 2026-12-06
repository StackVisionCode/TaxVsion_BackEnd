using BuildingBlocks.Messaging;
using BuildingBlocks.Messaging.SubscriptionIntegrationEvents;
using BuildingBlocks.Tenancy;
using Microsoft.Extensions.Logging.Abstractions;
using TaxVision.Subscription.Application.Entitlements.Commands.RecalculateEntitlements;
using TaxVision.Subscription.Application.Subscriptions.IntegrationEvents;
using TaxVision.Subscription.Domain.Plans;
using TaxVision.Subscription.Domain.Renewals;
using TaxVision.Subscription.Domain.Subscriptions;
using TaxVision.Subscription.Domain.ValueObjects;
using TaxVision.Subscription.Tests.TestDoubles;
using Xunit;

namespace TaxVision.Subscription.Tests.Application;

/// <summary>Suspender o cerrar la oficina en Tenant retiene su cobro; reactivarla lo libera.</summary>
public sealed class TenantStatusChangedConsumerTests
{
    private static readonly DateTime Now = DateTime.UtcNow;

    [Fact]
    public async Task Suspending_the_office_holds_its_billing()
    {
        var subscription = ActiveSubscription();
        var unitOfWork = new FakeUnitOfWork();

        await Handle(Event(subscription.TenantId, "Suspended", isActive: false, version: 2), subscription, unitOfWork);

        Assert.True(subscription.IsBillingHeld);
        Assert.Equal(1, unitOfWork.SaveChangesCallCount);
    }

    [Fact]
    public async Task Changing_the_hold_recalculates_the_office_modules()
    {
        var subscription = ActiveSubscription();
        var bus = new CapturingMessageBus();

        await TenantStatusChangedConsumer.Handle(
            Event(subscription.TenantId, "Suspended", isActive: false, version: 2),
            new FakeSubscriptionRepo(subscription),
            new FakeUnitOfWork(),
            bus,
            NullLogger<TenantSubscription>.Instance,
            CancellationToken.None
        );

        Assert.Contains(
            bus.Published,
            message => message is RecalculateEntitlementsCommand command && command.TenantId == subscription.TenantId
        );
    }

    [Fact]
    public async Task Reactivating_the_office_releases_the_hold()
    {
        var subscription = ActiveSubscription();
        subscription.ApplyTenantStatus(tenantIsActive: false, tenantVersion: 2, Now);
        var unitOfWork = new FakeUnitOfWork();

        await Handle(Event(subscription.TenantId, "Active", isActive: true, version: 3), subscription, unitOfWork);

        Assert.False(subscription.IsBillingHeld);
        Assert.Equal(1, unitOfWork.SaveChangesCallCount);
    }

    [Fact]
    public async Task Suspension_supersedes_pending_renewal_charges()
    {
        var subscription = ActiveSubscription();
        var key = RenewalInDunning(subscription);
        var bus = new CapturingMessageBus();

        await Handle(Event(subscription.TenantId, "Suspended", isActive: false, version: 2), subscription, bus);

        var superseded = Assert.Single(bus.Published.OfType<RenewalChargesSupersededIntegrationEvent>());
        Assert.Equal(subscription.TenantId, superseded.TenantId);
        Assert.Equal([key], superseded.IdempotencyKeys);
        Assert.Equal(RenewalStatus.Cancelled, subscription.FindRenewalByIdempotencyKey(key)!.Status);
    }

    [Fact]
    public async Task A_repeated_suspension_supersedes_nothing_again()
    {
        var subscription = ActiveSubscription();
        RenewalInDunning(subscription);
        var suspended = Event(subscription.TenantId, "Suspended", isActive: false, version: 2);
        await Handle(suspended, subscription, new CapturingMessageBus());
        var bus = new CapturingMessageBus();
        var unitOfWork = new FakeUnitOfWork();

        await Handle(suspended, subscription, unitOfWork, bus);

        Assert.Empty(bus.Published);
        Assert.Equal(0, unitOfWork.SaveChangesCallCount);
    }

    [Fact]
    public async Task Closure_closes_subscription()
    {
        var subscription = ActiveSubscription();
        var unitOfWork = new FakeUnitOfWork();

        await Handle(Event(subscription.TenantId, "Closed", isActive: false, version: 2), subscription, unitOfWork);

        Assert.True(subscription.IsBillingHeld);
        Assert.True(subscription.CancelAtPeriodEnd);
        Assert.Equal("TenantClosed", subscription.CancellationReason);
        Assert.Equal(SubscriptionStatus.Active, subscription.Status);
        Assert.Equal(1, unitOfWork.SaveChangesCallCount);
    }

    [Fact]
    public async Task Closure_after_a_suspension_also_closes_the_subscription()
    {
        var subscription = ActiveSubscription();
        await Handle(
            Event(subscription.TenantId, "Suspended", isActive: false, version: 2),
            subscription,
            new FakeUnitOfWork()
        );
        var unitOfWork = new FakeUnitOfWork();

        await Handle(Event(subscription.TenantId, "Closed", isActive: false, version: 3), subscription, unitOfWork);

        Assert.True(subscription.CancelAtPeriodEnd);
        Assert.Equal(3, subscription.BillingHoldTenantVersion);
        Assert.Equal(1, unitOfWork.SaveChangesCallCount);
    }

    [Fact]
    public async Task An_older_closure_does_not_undo_a_newer_status()
    {
        var subscription = ActiveSubscription();
        await Handle(
            Event(subscription.TenantId, "Active", isActive: true, version: 5),
            subscription,
            new FakeUnitOfWork()
        );
        var unitOfWork = new FakeUnitOfWork();

        await Handle(Event(subscription.TenantId, "Closed", isActive: false, version: 4), subscription, unitOfWork);

        Assert.False(subscription.IsBillingHeld);
        Assert.False(subscription.CancelAtPeriodEnd);
        Assert.Equal(0, unitOfWork.SaveChangesCallCount);
    }

    [Fact]
    public async Task The_platform_office_and_offices_without_subscription_are_ignored()
    {
        var unitOfWork = new FakeUnitOfWork();

        await Handle(Event(PlatformTenant.Id, "Suspended", isActive: false, version: 1), null, unitOfWork);
        await Handle(Event(Guid.NewGuid(), "Suspended", isActive: false, version: 1), null, unitOfWork);

        Assert.Equal(0, unitOfWork.SaveChangesCallCount);
    }

    private static Task Handle(
        TenantStatusChangedIntegrationEvent evt,
        TenantSubscription? subscription,
        FakeUnitOfWork unitOfWork
    ) => Handle(evt, subscription, unitOfWork, new CapturingMessageBus());

    private static Task Handle(
        TenantStatusChangedIntegrationEvent evt,
        TenantSubscription subscription,
        CapturingMessageBus bus
    ) => Handle(evt, subscription, new FakeUnitOfWork(), bus);

    private static Task Handle(
        TenantStatusChangedIntegrationEvent evt,
        TenantSubscription? subscription,
        FakeUnitOfWork unitOfWork,
        CapturingMessageBus bus
    ) =>
        TenantStatusChangedConsumer.Handle(
            evt,
            new FakeSubscriptionRepo(subscription),
            unitOfWork,
            bus,
            NullLogger<TenantSubscription>.Instance,
            CancellationToken.None
        );

    // Renovación cuyo cobro falló y PaymentApp reintenta (dunning en curso).
    private static string RenewalInDunning(TenantSubscription subscription)
    {
        const string key = "subscription-renewal-dunning";
        subscription.BeginRenewal(key, Guid.Empty, Now);
        var renewal = subscription.FindRenewalByIdempotencyKey(key)!;
        renewal.MarkProcessing(Now);
        subscription.FailRenewal(renewal.Id, "card_declined", "Declined", true, Now.AddHours(6), Guid.Empty, Now);
        Assert.Equal(RenewalStatus.RetryScheduled, renewal.Status);
        return key;
    }

    private static TenantStatusChangedIntegrationEvent Event(
        Guid tenantId,
        string status,
        bool isActive,
        long version
    ) =>
        new()
        {
            ChangedTenantId = tenantId,
            Status = status,
            IsActive = isActive,
            TenantVersion = version,
        };

    private static TenantSubscription ActiveSubscription()
    {
        var plan = SubscriptionPlan
            .Create(PlanCode.Create("enterprise").Value, "Enterprise", "plan", PlanTier.Starter, Guid.Empty, Now)
            .Value;
        var version = SubscriptionPlanVersion
            .Create(plan.Id, 1, trialDaysDefault: 14, [BillingCycle.Monthly, BillingCycle.Yearly])
            .Value;
        plan.AddVersion(version, Guid.Empty, Now);
        plan.PublishVersion(version.Id, Now, Guid.Empty, Now);
        return TenantSubscription
            .ActivateImmediately(
                Guid.NewGuid(),
                plan,
                version,
                BillingCycle.Monthly,
                Now,
                Now.AddDays(30),
                Guid.Empty,
                Now
            )
            .Value;
    }
}
