using BuildingBlocks.Tenancy;
using Microsoft.EntityFrameworkCore;
using TaxVision.PaymentClient.Domain.RateLimiting;
using TaxVision.PaymentClient.Domain.Recurring;
using TaxVision.PaymentClient.Domain.Tenants;
using TaxVision.PaymentClient.Domain.ValueObjects;
using TaxVision.PaymentClient.Infrastructure.Persistence.Repositories;

namespace TaxVision.PaymentClient.Tests.Integration;

/// <summary>
/// GAP-44 contra el SQL Server real: los jobs no toman los recurrentes de una oficina sin plan vigente (proyección
/// del plan sin módulos). El recurrente no se cancela y vuelve a tomarse cuando la oficina recupera el plan.
/// </summary>
public sealed class TenantRecurringPaymentRepositoryTests : IAsyncLifetime
{
    private static readonly DateTime StartDate = DateTime.UtcNow.AddDays(-2);

    private readonly Guid _withoutPlanTenantId = Guid.NewGuid();
    private readonly Guid _withPlanTenantId = Guid.NewGuid();
    private readonly Guid _noProjectionTenantId = Guid.NewGuid();

    private Guid[] Tenants => [_withoutPlanTenantId, _withPlanTenantId, _noProjectionTenantId];

    public async Task InitializeAsync()
    {
        await using var db = PaymentClientTestDatabase.NewContext(Guid.Empty);
        foreach (var tenantId in Tenants)
            db.Tenants.Add(
                Tenant.Register(tenantId, "Office", $"o-{tenantId:N}", TenantKind.Customer, "Etc/UTC", StartDate).Value
            );

        db.TenantPlanCodeProjections.Add(Projection(_withoutPlanTenantId, revision: 1, []));
        db.TenantPlanCodeProjections.Add(Projection(_withPlanTenantId, revision: 1, ["signatures"]));
        await db.SaveChangesAsync();
    }

    public async Task DisposeAsync()
    {
        await using var db = PaymentClientTestDatabase.NewContext(Guid.Empty);
        var tenants = Tenants;
        await db
            .TenantRecurringPayments.IgnoreQueryFilters()
            .Where(p => tenants.Contains(p.TenantId))
            .ExecuteDeleteAsync();
        await db
            .TenantPlanCodeProjections.IgnoreQueryFilters()
            .Where(p => tenants.Contains(p.TenantId))
            .ExecuteDeleteAsync();
        await db.Tenants.Where(t => tenants.Contains(t.Id)).ExecuteDeleteAsync();
    }

    [Fact]
    public async Task Skips_offices_without_active_plan()
    {
        var withoutPlan = await SavePlanAsync(_withoutPlanTenantId);
        var withPlan = await SavePlanAsync(_withPlanTenantId);
        var noProjection = await SavePlanAsync(_noProjectionTenantId);

        var due = await DueAsync(RecurringScheduleStatus.Pending, DateTime.UtcNow);

        Assert.DoesNotContain(withoutPlan, due);
        Assert.Contains(withPlan, due);
        // Sin proyección del plan todavía: se sigue cobrando.
        Assert.Contains(noProjection, due);
        // Saltado, no cancelado.
        Assert.Equal(RecurringStatus.Active, await StatusAsync(withoutPlan));
    }

    [Fact]
    public async Task Retries_of_offices_without_active_plan_are_skipped()
    {
        var withoutPlan = await SavePlanAsync(_withoutPlanTenantId, failOnce: true);
        var withPlan = await SavePlanAsync(_withPlanTenantId, failOnce: true);

        var due = await DueAsync(RecurringScheduleStatus.RetryPending, DateTime.UtcNow.AddDays(30));

        Assert.DoesNotContain(withoutPlan, due);
        Assert.Contains(withPlan, due);
    }

    [Fact]
    public async Task Office_that_recovers_its_plan_is_charged_again()
    {
        var planId = await SavePlanAsync(_withoutPlanTenantId);
        Assert.DoesNotContain(planId, await DueAsync(RecurringScheduleStatus.Pending, DateTime.UtcNow));

        await using (var db = PaymentClientTestDatabase.NewContext(Guid.Empty))
        {
            var projection = await db
                .TenantPlanCodeProjections.IgnoreQueryFilters()
                .SingleAsync(p => p.TenantId == _withoutPlanTenantId);
            projection.ApplyIfNewer("enterprise", 2, ["signatures"]);
            await db.SaveChangesAsync();
        }

        Assert.Contains(planId, await DueAsync(RecurringScheduleStatus.Pending, DateTime.UtcNow));
    }

    private static TenantPlanCodeProjection Projection(Guid tenantId, long revision, string[] modules)
    {
        var projection = TenantPlanCodeProjection.Create(tenantId, "enterprise", revision);
        projection.ApplyIfNewer("enterprise", revision, modules);
        return projection;
    }

    private static async Task<Guid> SavePlanAsync(Guid tenantId, bool failOnce = false)
    {
        var plan = TenantRecurringPayment
            .Create(
                tenantId,
                Guid.NewGuid(),
                PaymentProviderCode.Stripe,
                "pm_123",
                Money.Create(1999, "USD").Value,
                PaymentPurpose.Create(PaymentPurposeKind.RetainerPayment, "plan-001").Value,
                BillingCycle.Monthly,
                null,
                StartDate,
                null,
                null,
                RetryPolicy.Default,
                null,
                null,
                Guid.Empty,
                StartDate
            )
            .Value;
        var scheduleId = plan.GenerateSchedules(1, StartDate).Value.Single();
        if (failOnce)
        {
            plan.MarkScheduleProcessing(scheduleId, Guid.Empty, StartDate);
            plan.RecordFailure(scheduleId, "card_declined", Guid.Empty, StartDate);
        }

        await using var db = PaymentClientTestDatabase.NewContext(tenantId);
        db.TenantRecurringPayments.Add(plan);
        await db.SaveChangesAsync();
        return plan.Id;
    }

    private static async Task<RecurringStatus> StatusAsync(Guid planId)
    {
        await using var db = PaymentClientTestDatabase.NewContext(Guid.Empty);
        return await db
            .TenantRecurringPayments.IgnoreQueryFilters()
            .Where(p => p.Id == planId)
            .Select(p => p.Status)
            .SingleAsync();
    }

    private static async Task<IReadOnlyList<Guid>> DueAsync(RecurringScheduleStatus status, DateTime cutoffUtc)
    {
        await using var db = PaymentClientTestDatabase.NewContext(Guid.Empty);
        var plans = await new TenantRecurringPaymentRepository(db).GetWithDueSchedulesAsync(status, cutoffUtc, 1000);
        return plans.Select(p => p.Id).ToList();
    }
}
