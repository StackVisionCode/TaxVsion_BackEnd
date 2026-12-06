using TaxVision.Tenant.Application.Tenants.Platform;

namespace TaxVision.Tenant.Tests.Application;

/// <summary>V2-F6-L08: oficinas de clientes por estado y altas por mes (UTC), sin datos de sus clientes.</summary>
public sealed class GetPlatformTenantMetricsQueryTests
{
    private static readonly DateTime Now = new(2026, 12, 4, 9, 0, 0, DateTimeKind.Utc);

    [Fact]
    public async Task Counts_offices_by_status_and_fills_months_without_signups()
    {
        var reader = new FakeMetricsReader(
            new Dictionary<string, int>
            {
                ["Active"] = 7,
                ["Suspended"] = 1,
                ["Closed"] = 2,
            },
            new Dictionary<string, int> { ["2026-10"] = 3, ["2026-12"] = 1 }
        );

        var result = await GetPlatformTenantMetricsHandler.Handle(
            new GetPlatformTenantMetricsQuery(Months: 3),
            reader,
            new FixedClock(Now),
            CancellationToken.None
        );

        Assert.Equal(10, result.Value.Total);
        Assert.Equal(7, result.Value.ByStatus.Single(s => s.Status == "Active").Count);
        Assert.Equal(
            [("2026-10", 3), ("2026-11", 0), ("2026-12", 1)],
            result.Value.SignupsByMonth.Select(m => (m.Month, m.Signups))
        );
        Assert.Equal(new DateTime(2026, 10, 1, 0, 0, 0, DateTimeKind.Utc), reader.FromUtc);
    }

    [Fact]
    public async Task Rejects_a_window_out_of_range()
    {
        var result = await GetPlatformTenantMetricsHandler.Handle(
            new GetPlatformTenantMetricsQuery(Months: 0),
            new FakeMetricsReader(new Dictionary<string, int>(), new Dictionary<string, int>()),
            new FixedClock(Now),
            CancellationToken.None
        );

        Assert.Equal("Tenant.MetricsWindow", result.Error.Code);
    }

    private sealed class FixedClock(DateTime nowUtc) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => new(nowUtc);
    }

    private sealed class FakeMetricsReader(
        IReadOnlyDictionary<string, int> byStatus,
        IReadOnlyDictionary<string, int> byMonth
    ) : IPlatformTenantMetricsReader
    {
        public DateTime? FromUtc { get; private set; }

        public Task<IReadOnlyDictionary<string, int>> CountByStatusAsync(CancellationToken ct = default) =>
            Task.FromResult(byStatus);

        public Task<IReadOnlyDictionary<string, int>> CountSignupsByMonthAsync(
            DateTime fromUtc,
            CancellationToken ct = default
        )
        {
            FromUtc = fromUtc;
            return Task.FromResult(byMonth);
        }
    }
}
