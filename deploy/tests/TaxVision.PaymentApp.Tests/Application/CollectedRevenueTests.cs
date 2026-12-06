using TaxVision.PaymentApp.Application.Admin.Queries;
using TaxVision.PaymentApp.Domain.SaaSPayments;
using TaxVision.PaymentApp.Tests.TestDoubles;

namespace TaxVision.PaymentApp.Tests.Application;

/// <summary>Cobrado neto (bruto − reembolsado) por mes y tipo, y conteos por estado.</summary>
public sealed class CollectedRevenueTests
{
    private static readonly DateTime From = new(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc);
    private static readonly DateTime To = new(2026, 3, 1, 0, 0, 0, DateTimeKind.Utc);

    [Fact]
    public async Task Net_is_gross_minus_refunded_per_month_and_type()
    {
        var reader = new FakeSaaSPaymentAdminReader
        {
            Paid =
            [
                new RevenueRow(2026, 1, SaaSPaymentType.SubscriptionRenewal, "USD", 10_000, 2),
                new RevenueRow(2026, 2, SaaSPaymentType.SubscriptionRenewal, "USD", 5_000, 1),
                new RevenueRow(2026, 2, SaaSPaymentType.WalletTopUp, "USD", 2_000, 1),
            ],
            Refunded = [new RevenueRow(2026, 2, SaaSPaymentType.SubscriptionRenewal, "USD", 1_500, 1)],
        };

        var result = await GetCollectedRevenueHandler.Handle(
            new GetCollectedRevenueQuery(From, To, "month,type"),
            reader,
            CancellationToken.None
        );

        Assert.True(result.IsSuccess);
        var february = Assert.Single(
            result.Value.Buckets,
            b => b.Month == 2 && b.Type == nameof(SaaSPaymentType.SubscriptionRenewal)
        );
        Assert.Equal(5_000, february.GrossCents);
        Assert.Equal(1_500, february.RefundedCents);
        Assert.Equal(3_500, february.NetCents);

        var total = Assert.Single(result.Value.Totals);
        Assert.Equal(17_000, total.GrossCents);
        Assert.Equal(15_500, total.NetCents);
        Assert.Equal(4, total.Payments);
        Assert.False(string.IsNullOrWhiteSpace(result.Value.Definition));
    }

    [Fact]
    public async Task Group_by_month_merges_types()
    {
        var reader = new FakeSaaSPaymentAdminReader
        {
            Paid =
            [
                new RevenueRow(2026, 2, SaaSPaymentType.SubscriptionRenewal, "USD", 5_000, 1),
                new RevenueRow(2026, 2, SaaSPaymentType.WalletTopUp, "USD", 2_000, 1),
            ],
        };

        var result = await GetCollectedRevenueHandler.Handle(
            new GetCollectedRevenueQuery(From, To, "month"),
            reader,
            CancellationToken.None
        );

        var bucket = Assert.Single(result.Value.Buckets);
        Assert.Null(bucket.Type);
        Assert.Equal(7_000, bucket.NetCents);
    }

    [Theory]
    [InlineData(400)]
    [InlineData(-1)]
    public async Task Rejects_ranges_over_a_year_or_inverted(int days)
    {
        var result = await GetCollectedRevenueHandler.Handle(
            new GetCollectedRevenueQuery(From, From.AddDays(days), null),
            new FakeSaaSPaymentAdminReader(),
            CancellationToken.None
        );

        Assert.True(result.IsFailure);
        Assert.Equal("Revenue.InvalidRange", result.Error.Code);
    }

    [Fact]
    public async Task Rejects_an_unknown_grouping()
    {
        var result = await GetCollectedRevenueHandler.Handle(
            new GetCollectedRevenueQuery(From, To, "tenant"),
            new FakeSaaSPaymentAdminReader(),
            CancellationToken.None
        );

        Assert.Equal("Revenue.InvalidGroupBy", result.Error.Code);
    }

    [Fact]
    public async Task Stats_return_the_counts_by_status()
    {
        var result = await GetSaaSPaymentStatsHandler.Handle(
            new GetSaaSPaymentStatsQuery(From, To),
            new FakeSaaSPaymentAdminReader { Counts = new SaaSPaymentStatusCounts(10, 3, 2, 1, 1, 0, 4) },
            CancellationToken.None
        );

        Assert.True(result.IsSuccess);
        Assert.Equal(10, result.Value.Succeeded);
        Assert.Equal(2, result.Value.InDunning);
        Assert.Equal(4, result.Value.ReviewPending);
    }
}
