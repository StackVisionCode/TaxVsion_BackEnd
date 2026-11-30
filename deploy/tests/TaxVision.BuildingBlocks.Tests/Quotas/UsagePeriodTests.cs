using System.Globalization;
using System.Text.Json;
using BuildingBlocks.Quotas;
using BuildingBlocks.TimeZones;
using Xunit;

namespace TaxVision.BuildingBlocks.Tests.Quotas;

/// <summary>
/// Período de una cuota: desde el día del ancla a medianoche de la oficina; día 29–31 → último día del mes corto;
/// sin ancla, el mes UTC. Los vectores (`deploy/tests/Shared/usage-period-vectors.json`) los comparte Node.
/// </summary>
public sealed class UsagePeriodTests
{
    private const string VectorsPath = "deploy/tests/Shared/usage-period-vectors.json";

    public static IEnumerable<object?[]> Vectors() =>
        JsonDocument
            .Parse(ReadRepoFile(VectorsPath))
            .RootElement.GetProperty("periods")
            .EnumerateArray()
            .Select(v =>
                new object?[]
                {
                    v.GetProperty("nowUtc").GetString()!,
                    v.GetProperty("anchorUtc").GetString(),
                    v.GetProperty("zone").GetString()!,
                    v.GetProperty("key").GetString()!,
                    v.GetProperty("startUtc").GetString()!,
                    v.GetProperty("endUtc").GetString()!,
                }
            );

    [Theory]
    [MemberData(nameof(Vectors))]
    public void Shared_vectors_give_the_same_key_start_and_end(
        string nowUtc,
        string? anchorUtc,
        string zone,
        string key,
        string startUtc,
        string endUtc
    )
    {
        var period = UsagePeriod.MonthOf(Utc(nowUtc), anchorUtc is null ? null : Utc(anchorUtc), zone);

        Assert.Equal(key, period.Key);
        Assert.Equal(Utc(startUtc), period.StartUtc);
        Assert.Equal(Utc(endUtc), period.EndUtc);
        Assert.Equal(DateTimeKind.Utc, period.StartUtc.Kind);
    }

    [Fact]
    public void An_anchor_on_the_31st_ends_on_the_last_day_of_february()
    {
        var anchor = new DateTime(2027, 1, 31, 15, 0, 0, DateTimeKind.Utc);

        var january = UsagePeriod.MonthOf(new DateTime(2027, 2, 10, 12, 0, 0, DateTimeKind.Utc), anchor, "UTC");
        var february = UsagePeriod.MonthOf(new DateTime(2027, 3, 1, 12, 0, 0, DateTimeKind.Utc), anchor, "UTC");

        Assert.Equal("2027-01-31", january.Key);
        Assert.Equal(new DateTime(2027, 2, 28, 0, 0, 0, DateTimeKind.Utc), january.EndUtc);
        Assert.Equal("2027-02-28", february.Key);
        Assert.Equal(new DateTime(2027, 3, 31, 0, 0, 0, DateTimeKind.Utc), february.EndUtc);
    }

    [Fact]
    public void The_key_uses_the_office_local_date()
    {
        // 05:30Z del 15-nov = 00:30 del 15-nov en Nueva York.
        var period = UsagePeriod.MonthOf(
            new DateTime(2026, 11, 15, 5, 30, 0, DateTimeKind.Utc),
            new DateTime(2026, 3, 15, 14, 0, 0, DateTimeKind.Utc),
            "America/New_York"
        );

        Assert.Equal("2026-11-15", period.Key);
        Assert.True(period.Contains(new DateTime(2026, 12, 15, 4, 59, 59, DateTimeKind.Utc)));
        Assert.False(period.Contains(new DateTime(2026, 12, 15, 5, 0, 0, DateTimeKind.Utc)));
    }

    [Fact]
    public void Without_an_anchor_the_period_is_the_utc_calendar_month()
    {
        var period = UsagePeriod.MonthOf(new DateTime(2026, 11, 30, 23, 0, 0, DateTimeKind.Utc), null, "Asia/Tokyo");

        Assert.Equal("2026-11-01", period.Key);
        Assert.Equal(new DateTime(2026, 12, 1, 0, 0, 0, DateTimeKind.Utc), period.EndUtc);
    }

    [Fact]
    public void An_unknown_zone_falls_back_to_utc()
    {
        var period = UsagePeriod.MonthOf(
            new DateTime(2026, 11, 20, 2, 0, 0, DateTimeKind.Utc),
            new DateTime(2026, 1, 20, 12, 0, 0, DateTimeKind.Utc),
            "Not/AZone"
        );

        Assert.Equal("2026-11-20", period.Key);
        Assert.Equal(new DateTime(2026, 11, 20, 0, 0, 0, DateTimeKind.Utc), period.StartUtc);
    }

    [Fact]
    public void Capacity_and_concurrency_use_one_ongoing_period()
    {
        Assert.Equal(UsagePeriod.OngoingKey, UsagePeriod.Ongoing.Key);
        Assert.Null(UsagePeriod.Ongoing.EndUtc);
        Assert.True(UsagePeriod.Ongoing.Contains(DateTime.UtcNow));
    }

    private static DateTime Utc(string value) =>
        DateTime.Parse(
            value,
            CultureInfo.InvariantCulture,
            DateTimeStyles.AdjustToUniversal | DateTimeStyles.AssumeUniversal
        );

    private static string ReadRepoFile(string relativePath)
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null)
        {
            var candidate = Path.Combine(dir.FullName, relativePath.Replace('/', Path.DirectorySeparatorChar));
            if (File.Exists(candidate))
                return File.ReadAllText(candidate);
            dir = dir.Parent;
        }

        throw new FileNotFoundException($"Could not locate '{relativePath}' from {AppContext.BaseDirectory}.");
    }
}
