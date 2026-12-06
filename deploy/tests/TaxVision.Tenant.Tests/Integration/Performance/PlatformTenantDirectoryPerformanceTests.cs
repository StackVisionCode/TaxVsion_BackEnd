using TaxVision.Tenant.Application.Tenants.Platform;
using TaxVision.Tenant.Domain.Enums;
using TaxVision.Tenant.Domain.RateLimiting;
using TaxVision.Tenant.Infrastructure.Persistence;
using TaxVision.Tenant.Tests.Integration;
using TaxVision.Testing.PlatformAuthorization;
using DomainTenant = TaxVision.Tenant.Domain.Tenant;

namespace TaxVision.Tenant.Tests.Integration.Performance;

/// <summary>
/// V2-F9-L02 (PA-F10-03): el directorio de oficinas y sus métricas con 20 000 oficinas sintéticas (una de cada diez
/// suspendida, 90 % con proyección comercial) en una base temporal propia que se borra al terminar.
/// </summary>
[Trait("Category", "Performance")]
public sealed class PlatformTenantDirectoryPerformanceTests : IAsyncLifetime
{
    private const int Offices = 20_000;
    private const double BudgetMs = 1_000;
    private static readonly DateTime Now = new(2026, 12, 1, 0, 0, 0, DateTimeKind.Utc);
    private static readonly string[] Plans = ["starter", "professional", "enterprise"];
    private readonly TenantTemporaryDatabase _database = new();

    public async Task InitializeAsync()
    {
        await _database.CreateAsync();
        for (var start = 0; start < Offices; start += 2_000)
        {
            await using var db = _database.NewContext();
            db.ChangeTracker.AutoDetectChangesEnabled = false;
            for (var i = start; i < start + 2_000; i++)
            {
                var tenant = DomainTenant
                    .Create($"Synthetic Tax Office {i:D5}", $"perf-{i:D5}", "Etc/UTC", Now.AddDays(-(i % 1_500)))
                    .Value;
                if (i % 10 == 0)
                    tenant.Suspend();
                db.Tenants.Add(tenant);
                if (i % 10 == 9)
                    continue;
                var projection = TenantPlanCodeProjection.Create(tenant.Id, Plans[i % Plans.Length], 1);
                projection.ApplyCommercial(1, i % 7 == 0 ? "PastDue" : "Active", i % 13 == 0, Now.AddDays(-3));
                db.TenantPlanCodeProjections.Add(projection);
            }

            await db.SaveChangesAsync();
        }
    }

    public Task DisposeAsync() => _database.DropAsync();

    [Fact(Timeout = 600_000)]
    public async Task Directory_and_metrics_stay_fast_with_twenty_thousand_offices()
    {
        var scenarios = new (string Name, PlatformTenantFilter Filter, int Page)[]
        {
            ("sin filtro, por nombre", new(), 1),
            ("sin filtro, página 300", new(), 300),
            ("búsqueda", new(Search: "Office 1234"), 1),
            ("suspendidas", new(Status: EnumTenantStatus.TenantStatus.Suspended), 1),
            ("plan + comercial", new(CommercialStatus: "PastDue", PlanCode: "professional"), 1),
            ("retenidas, más recientes", new(BillingHeld: true, Sort: "-created"), 1),
        };

        var slow = new List<string>();
        foreach (var (name, filter, page) in scenarios)
            await MeasureAsync(
                "GET /tenant/platform/tenants",
                name,
                async db =>
                {
                    var result = await new PlatformTenantReader(db).ListAsync(filter, page, 50);
                    Assert.True(result.Total > 0, name);
                },
                slow
            );

        await MeasureAsync(
            "GET /tenant/platform/tenants/metrics",
            "estado + altas por mes",
            async db =>
            {
                var reader = new PlatformTenantMetricsReader(db);
                Assert.Equal(Offices, (await reader.CountByStatusAsync()).Values.Sum());
                Assert.NotEmpty(await reader.CountSignupsByMonthAsync(Now.AddMonths(-12)));
            },
            slow
        );

        Assert.True(slow.Count == 0, "Listados lentos: " + string.Join("; ", slow));
    }

    private async Task MeasureAsync(string listing, string name, Func<TenantDbContext, Task> run, List<string> slow)
    {
        var median = await PlatformListTiming.MedianAsync(
            "Tenant",
            listing,
            name,
            async () =>
            {
                await using var db = _database.NewContext();
                await run(db);
            }
        );
        if (median > BudgetMs)
            slow.Add($"{name}: {median:F0} ms");
    }
}
