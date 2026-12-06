using TaxVision.Subscription.Application.Admin.Queries;
using TaxVision.Subscription.Domain.Metrics;
using TaxVision.Subscription.Domain.Subscriptions;
using TaxVision.Subscription.Domain.ValueObjects;

namespace TaxVision.Subscription.Tests.Application;

/// <summary>V2-F6-L08: conteos por estado y plan, movimientos por mes y MRR/ARR con la fórmula única.</summary>
public sealed class GetCommercialMetricsQueryTests
{
    private static readonly DateTime Now = new(2026, 12, 4, 12, 0, 0, DateTimeKind.Utc);

    [Fact]
    public async Task Counts_by_status_plan_and_month_and_uses_the_single_formula()
    {
        var reader = new FakeMetricsReader(
            [
                new(Guid.NewGuid(), "enterprise", SubscriptionStatus.Active, Now.AddDays(-2), null, null),
                new(Guid.NewGuid(), "enterprise", SubscriptionStatus.Trialing, Now.AddMonths(-1), null, null),
                new(Guid.NewGuid(), "pro", SubscriptionStatus.Cancelled, Now.AddMonths(-5), Now.AddDays(-1), null),
                new(Guid.NewGuid(), "pro", SubscriptionStatus.Expired, Now.AddMonths(-20), null, Now.AddMonths(-1)),
            ],
            [
                new(
                    Guid.NewGuid(),
                    "enterprise",
                    SubscriptionStatus.Active,
                    false,
                    false,
                    BillingCycle.Monthly,
                    10_000,
                    "USD",
                    [],
                    null
                ),
                new(
                    Guid.NewGuid(),
                    "enterprise",
                    SubscriptionStatus.Active,
                    true,
                    false,
                    BillingCycle.Monthly,
                    10_000,
                    "USD",
                    [],
                    null
                ),
            ]
        );

        var result = await GetCommercialMetricsHandler.Handle(
            new GetCommercialMetricsQuery(Months: 3),
            reader,
            TimeProviderAt(Now),
            CancellationToken.None
        );

        var metrics = result.Value;
        Assert.Equal(1, metrics.SubscriptionsByStatus.Single(s => s.Status == "Active").Count);
        Assert.Equal(2, metrics.SubscriptionsByPlan.Where(p => p.PlanCode == "pro").Sum(p => p.Count));
        Assert.Equal(["2026-10", "2026-11", "2026-12"], metrics.Months.Select(m => m.Month));
        var december = metrics.Months[^1];
        Assert.Equal((1, 1, 0), (december.New, december.Cancelled, december.Expired));
        Assert.Equal(1, metrics.Months[1].Expired);
        var mrr = Assert.Single(metrics.ContractedMrr);
        Assert.Equal((10_000L, 120_000L, 1), (mrr.MrrCents, mrr.ArrCents, mrr.PayingOffices));
    }

    [Fact]
    public async Task Rejects_a_window_out_of_range()
    {
        var result = await GetCommercialMetricsHandler.Handle(
            new GetCommercialMetricsQuery(Months: 99),
            new FakeMetricsReader([], []),
            TimeProviderAt(Now),
            CancellationToken.None
        );

        Assert.Equal("Metrics.InvalidWindow", result.Error.Code);
    }

    private static TimeProvider TimeProviderAt(DateTime nowUtc) => new FixedTimeProvider(nowUtc);

    private sealed class FixedTimeProvider(DateTime nowUtc) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => new(nowUtc);
    }

    private sealed class FakeMetricsReader(IReadOnlyList<SubscriptionMetricRow> rows, IReadOnlyList<MrrOffice> offices)
        : ICommercialMetricsReader
    {
        public Task<IReadOnlyList<SubscriptionMetricRow>> ListSubscriptionsAsync(CancellationToken ct = default) =>
            Task.FromResult(rows);

        public Task<IReadOnlyList<MrrOffice>> ListMrrOfficesAsync(DateTime nowUtc, CancellationToken ct = default) =>
            Task.FromResult(offices);
    }
}
