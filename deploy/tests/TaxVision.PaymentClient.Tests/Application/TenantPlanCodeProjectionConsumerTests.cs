using BuildingBlocks.Messaging.SubscriptionIntegrationEvents;
using BuildingBlocks.RateLimiting;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using TaxVision.PaymentClient.Application.RateLimiting.Consumers;
using TaxVision.PaymentClient.Domain.RateLimiting;
using TaxVision.PaymentClient.Domain.Recurring;
using TaxVision.PaymentClient.Domain.ValueObjects;
using TaxVision.PaymentClient.Infrastructure.Persistence.Repositories;

namespace TaxVision.PaymentClient.Tests.Application;

/// <summary>GAP-44: los recurrentes de una oficina sin plan se saltan, no se cancelan, y al recuperar el plan se cobra
/// desde el período siguiente, sin atrasos.</summary>
public sealed class TenantPlanCodeProjectionConsumerTests
{
    private readonly string _dbName = Guid.NewGuid().ToString();
    private readonly Guid _tenantId = Guid.NewGuid();

    [Fact]
    public async Task Plan_recovery_skips_the_periods_due_without_plan_and_charges_from_the_next()
    {
        await SeedProjectionAsync(revision: 1, enabledModules: []);
        var planId = await SeedPlanStartingAtAsync(DateTime.UtcNow.AddMonths(-3).AddDays(-1));

        await HandleAsync(revision: 2, enabledModules: ["signatures"]);

        var plan = await LoadPlanAsync(planId);
        Assert.Equal(RecurringStatus.Active, plan.Status);
        Assert.DoesNotContain(
            plan.Schedules,
            s => s.Status == RecurringScheduleStatus.Pending && s.ScheduledDate <= DateTime.UtcNow
        );
        var next = Assert.Single(plan.Schedules, s => s.Status == RecurringScheduleStatus.Pending);
        Assert.True(next.ScheduledDate > DateTime.UtcNow);
        Assert.Equal(4, plan.Schedules.Count(s => s.Status == RecurringScheduleStatus.Skipped));
    }

    [Fact]
    public async Task Losing_the_plan_keeps_the_recurring_active_and_its_schedule_pending()
    {
        await SeedProjectionAsync(revision: 1, enabledModules: ["signatures"]);
        var planId = await SeedPlanStartingAtAsync(DateTime.UtcNow.AddDays(-1));

        await HandleAsync(revision: 2, enabledModules: []);

        var plan = await LoadPlanAsync(planId);
        Assert.Equal(RecurringStatus.Active, plan.Status);
        Assert.Equal(RecurringScheduleStatus.Pending, plan.Schedules.Single().Status);
    }

    [Fact]
    public async Task Plan_change_of_an_office_with_plan_leaves_due_schedules_alone()
    {
        // Sin cambio para oficinas activas: solo la recuperación del plan omite períodos.
        await SeedProjectionAsync(revision: 1, enabledModules: ["signatures"]);
        var planId = await SeedPlanStartingAtAsync(DateTime.UtcNow.AddDays(-1));

        await HandleAsync(revision: 2, enabledModules: ["signatures", "documents"]);

        var plan = await LoadPlanAsync(planId);
        Assert.Equal(RecurringScheduleStatus.Pending, plan.Schedules.Single().Status);
    }

    [Fact]
    public async Task An_older_event_with_plan_does_not_skip_periods()
    {
        // Un aviso viejo no cambia la proyección: la oficina sigue sin plan y no se omite nada.
        await SeedProjectionAsync(revision: 5, enabledModules: []);
        var planId = await SeedPlanStartingAtAsync(DateTime.UtcNow.AddDays(-1));

        await HandleAsync(revision: 4, enabledModules: ["signatures"]);

        var plan = await LoadPlanAsync(planId);
        Assert.Equal(RecurringScheduleStatus.Pending, plan.Schedules.Single().Status);
    }

    private async Task SeedProjectionAsync(long revision, string[] enabledModules)
    {
        await using var db = InMemoryPaymentClient.CreateDb(_dbName);
        var projection = TenantPlanCodeProjection.Create(_tenantId, "enterprise", revision);
        projection.ApplyIfNewer("enterprise", revision, enabledModules);
        db.TenantPlanCodeProjections.Add(projection);
        await db.SaveChangesAsync();
    }

    private async Task<Guid> SeedPlanStartingAtAsync(DateTime startDate)
    {
        var plan = TenantRecurringPayment
            .Create(
                _tenantId,
                Guid.NewGuid(),
                PaymentProviderCode.Stripe,
                "pm_123",
                Money.Create(1999, "USD").Value,
                PaymentPurpose.Create(PaymentPurposeKind.RetainerPayment, "plan-001").Value,
                BillingCycle.Monthly,
                null,
                startDate,
                null,
                null,
                RetryPolicy.Default,
                null,
                null,
                Guid.Empty,
                startDate
            )
            .Value;
        plan.GenerateSchedules(1, startDate);

        await using var db = InMemoryPaymentClient.CreateDb(_dbName);
        db.TenantRecurringPayments.Add(plan);
        await db.SaveChangesAsync();
        return plan.Id;
    }

    private async Task HandleAsync(long revision, string[] enabledModules)
    {
        await using var db = InMemoryPaymentClient.CreateDb(_dbName);
        await TenantPlanCodeProjectionConsumer.Handle(
            new TenantEntitlementsChangedIntegrationEvent
            {
                TenantId = _tenantId,
                RevisionNumber = revision,
                ChangedKeys = [],
                PlanCode = "enterprise",
                SubscriptionStatus = "Active",
                SeatCount = 1,
                AvailableSeatCount = 0,
                EntitlementValues = enabledModules.ToDictionary(m => $"module.{m}", _ => "True"),
            },
            new TenantPlanCodeProjectionRepository(db),
            new TenantRecurringPaymentRepository(db),
            new NoCache(),
            db,
            new FixedCorrelationContext(),
            NullLogger<TenantPlanCodeProjection>.Instance,
            CancellationToken.None
        );
    }

    private async Task<TenantRecurringPayment> LoadPlanAsync(Guid planId)
    {
        await using var db = InMemoryPaymentClient.CreateDb(_dbName);
        return await db
            .TenantRecurringPayments.IgnoreQueryFilters()
            .Include(p => p.Schedules)
            .SingleAsync(p => p.Id == planId);
    }

    private sealed class NoCache : ITenantPlanCodeCacheInvalidator
    {
        public Task InvalidateAsync(Guid tenantId, CancellationToken ct = default) => Task.CompletedTask;
    }
}
