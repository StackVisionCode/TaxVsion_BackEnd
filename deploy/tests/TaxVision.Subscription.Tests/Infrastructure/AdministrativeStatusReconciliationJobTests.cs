using BuildingBlocks.Messaging.SubscriptionIntegrationEvents;
using TaxVision.Subscription.Application.Abstractions;
using TaxVision.Subscription.Application.Entitlements.Commands.RecalculateEntitlements;
using TaxVision.Subscription.Domain.Plans;
using TaxVision.Subscription.Domain.Renewals;
using TaxVision.Subscription.Domain.Subscriptions;
using TaxVision.Subscription.Domain.ValueObjects;
using TaxVision.Subscription.Infrastructure.Scheduling;
using TaxVision.Subscription.Tests.TestDoubles;
using Xunit;

namespace TaxVision.Subscription.Tests.Infrastructure;

/// <summary>
/// Red de seguridad diaria: si se perdió un <c>TenantStatusChanged</c>, el directorio de Tenant manda y se aplica lo
/// mismo que haría el consumidor (retención, cobros cortados, cierre).
/// </summary>
public sealed class AdministrativeStatusReconciliationJobTests
{
    private static readonly DateTime Now = DateTime.UtcNow;

    [Fact]
    public async Task Fixes_a_missed_status()
    {
        var subscription = ActiveSubscription();
        var key = RenewalInDunning(subscription);
        var bus = new CapturingMessageBus();

        var fixedIt = await Reconcile(subscription, bus, "Suspended", isActive: false, version: 4);

        Assert.True(fixedIt);
        Assert.True(subscription.IsBillingHeld);
        Assert.Equal(4, subscription.BillingHoldTenantVersion);
        Assert.Equal(
            [key],
            Assert.Single(bus.Published.OfType<RenewalChargesSupersededIntegrationEvent>()).IdempotencyKeys
        );
        Assert.Contains(
            bus.Published,
            message => message is RecalculateEntitlementsCommand command && command.TenantId == subscription.TenantId
        );
    }

    [Fact]
    public async Task A_missed_closure_closes_the_subscription()
    {
        var subscription = ActiveSubscription();

        var fixedIt = await Reconcile(subscription, new CapturingMessageBus(), "Closed", isActive: false, version: 7);

        Assert.True(fixedIt);
        Assert.True(subscription.CancelAtPeriodEnd);
    }

    [Fact]
    public async Task An_office_already_in_sync_is_left_alone()
    {
        var subscription = ActiveSubscription();
        await Reconcile(subscription, new CapturingMessageBus(), "Suspended", isActive: false, version: 4);
        var bus = new CapturingMessageBus();

        var fixedIt = await Reconcile(subscription, bus, "Suspended", isActive: false, version: 4);

        Assert.False(fixedIt);
        Assert.Empty(bus.Published);
    }

    [Fact]
    public async Task An_older_directory_entry_does_not_undo_a_newer_event()
    {
        var subscription = ActiveSubscription();
        subscription.ApplyTenantStatus(tenantIsActive: false, tenantVersion: 5, Now);
        var bus = new CapturingMessageBus();

        var fixedIt = await Reconcile(subscription, bus, "Active", isActive: true, version: 4);

        Assert.False(fixedIt);
        Assert.True(subscription.IsBillingHeld);
        Assert.Empty(bus.Published);
    }

    [Fact]
    public void Runs_once_a_day()
    {
        Assert.Equal(TimeSpan.FromDays(1), AdministrativeStatusReconciliationJob.Interval);
    }

    private static Task<bool> Reconcile(
        TenantSubscription subscription,
        CapturingMessageBus bus,
        string status,
        bool isActive,
        long version
    ) =>
        AdministrativeStatusReconciliationJob.ReconcileAsync(
            new FakeSubscriptionRepo(subscription),
            superseded => bus.PublishAsync(superseded),
            recalculate => bus.PublishAsync(recalculate),
            new TenantDirectoryStatus(subscription.TenantId, status, isActive, version),
            Now,
            "reconciliation",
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
