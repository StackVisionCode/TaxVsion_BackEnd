using BuildingBlocks.Messaging.SubscriptionIntegrationEvents;
using TaxVision.Subscription.Application.Catalog.Migrations;
using TaxVision.Subscription.Application.Subscriptions.DomainEvents;
using TaxVision.Subscription.Domain.Catalog;
using TaxVision.Subscription.Domain.Migrations;
using TaxVision.Subscription.Domain.Plans;
using TaxVision.Subscription.Domain.Subscriptions;
using TaxVision.Subscription.Domain.Subscriptions.Events;
using TaxVision.Subscription.Domain.ValueObjects;
using Wolverine;

namespace TaxVision.Subscription.Tests.Application;

// PRC-01 en planes: la migración de suscriptores que cambia el precio avisa a cada oficina con el evento de precio.
public sealed class PlanPriceChangeNoticeTests
{
    private static readonly DateTime Now = new(2026, 11, 29, 12, 0, 0, DateTimeKind.Utc);
    private static readonly Guid Admin = Guid.NewGuid();

    [Fact]
    public void A_plan_migration_with_a_new_price_announces_the_price_change_to_the_office()
    {
        var plan = SubscriptionPlan
            .Create(PlanCode.Create("pro").Value, "Pro", "Pro plan", PlanTier.Pro, Admin, Now)
            .Value;
        var from = Edition(plan.Id, 1, 49m);
        var to = Edition(plan.Id, 2, 59m);
        plan.AddVersion(from, Admin, Now);
        plan.PublishVersion(from.Id, Now, Admin, Now);
        plan.AddVersion(to, Admin, Now);
        plan.PublishVersion(to.Id, Now, Admin, Now);
        var office = TenantSubscription
            .ActivateImmediately(
                Guid.NewGuid(),
                plan,
                from,
                BillingCycle.Monthly,
                Now.AddDays(-20),
                Now.AddDays(10),
                Admin,
                Now
            )
            .Value;
        office.ClearDomainEvents();
        var migration = SubscriberMigration
            .Start(
                plan.Id,
                "pro",
                to.Id,
                2,
                SubscriberMigrationMode.AtNextRenewal,
                30,
                false,
                "Price review",
                Admin,
                [new SubscriberMigrationOfficePlan(office.TenantId, office.Id, null)],
                Now
            )
            .Value;
        Module[] catalog = [Module.Create("customers", "Customers", "Customers").Value];

        SubscriberMigrationSteps.ApplyToOffice(migration, office, plan, catalog, null, Now);

        var scheduled = Assert.Single(office.DomainEvents.OfType<SubscriptionVersionChangeScheduledDomainEvent>());
        var notice = SubscriptionPriceChangeScheduledDomainEventHandler.Handle(
            scheduled,
            new Envelope { CorrelationId = "corr-3" }
        );
        var announced = Assert.IsType<SubscriptionPriceChangeScheduledIntegrationEvent>(notice);
        Assert.Equal(office.TenantId, announced.TenantId);
        Assert.Equal("Plan", announced.ConceptKind);
        Assert.Equal("pro", announced.ConceptCode);
        Assert.Equal("Pro", announced.ConceptName);
        Assert.Equal("Monthly", announced.BillingCycle);
        Assert.Equal(
            (4_900L, 5_900L, "USD"),
            (announced.CurrentAmountCents, announced.NewAmountCents, announced.Currency)
        );
        Assert.Equal(office.ScheduledVersionAtUtc, announced.EffectiveAtUtc);
        Assert.Equal(migration.Id, announced.MigrationId);
        Assert.Equal("corr-3", announced.CorrelationId);
    }

    [Fact]
    public void An_edition_change_without_a_price_change_announces_no_price_change()
    {
        var scheduled = new SubscriptionVersionChangeScheduledDomainEvent(
            Guid.NewGuid(),
            Guid.NewGuid(),
            Guid.NewGuid(),
            "pro",
            Guid.NewGuid(),
            Guid.NewGuid(),
            Now.AddDays(40),
            Guid.NewGuid(),
            "storage 10 GB → 20 GB",
            SubscriptionStatus.Active,
            Admin,
            Now
        );

        Assert.Null(SubscriptionPriceChangeScheduledDomainEventHandler.Handle(scheduled, new Envelope()));
    }

    private static SubscriptionPlanVersion Edition(Guid planId, int number, decimal monthly)
    {
        var version = SubscriptionPlanVersion.Create(planId, number, 14, [BillingCycle.Monthly]).Value;
        PlanTestData.EnsurePublishableFeature(version);
        version.AddPriceTier(
            PlanPriceTier.Create(version.Id, BillingCycle.Monthly, 1, null, Money.Create(monthly, "USD").Value).Value
        );
        return version;
    }
}
