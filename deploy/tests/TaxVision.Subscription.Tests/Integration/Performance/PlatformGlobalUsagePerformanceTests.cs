extern alias BbTesting;

using BbTesting::TaxVision.BuildingBlocks.Testing.Integration;
using BuildingBlocks.Entitlements;
using BuildingBlocks.Tenancy;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging.Abstractions;
using TaxVision.Subscription.Application.Quotas;
using TaxVision.Subscription.Domain.Entitlements;
using TaxVision.Subscription.Domain.Plans;
using TaxVision.Subscription.Domain.Subscriptions;
using TaxVision.Subscription.Domain.ValueObjects;
using TaxVision.Subscription.Infrastructure.Configuration;
using TaxVision.Subscription.Infrastructure.Persistence;
using TaxVision.Subscription.Infrastructure.Persistence.Repositories;
using TaxVision.Testing.PlatformAuthorization;

namespace TaxVision.Subscription.Tests.Integration.Performance;

/// <summary>
/// V2-F9-L02 (PA-F10-03): el uso global y las oficinas cerca del tope con 10 000 oficinas sintéticas (una de cada diez
/// sin suscripción vigente), 12 claves y 6 meses de consumo (720 000 filas) y su foto completa de entitlements, en una base
/// temporal propia que se borra al terminar la corrida.
/// </summary>
[Trait("Category", "Performance")]
public sealed class PlatformGlobalUsagePerformanceTests : IAsyncLifetime
{
    private const int Offices = 10_000;
    private const double BudgetMs = 1_000;
    private static readonly DateTime Now = new(2026, 12, 1, 0, 0, 0, DateTimeKind.Utc);
    private static readonly string[] OtherKeys =
    [
        "clients.max_portal_accounts",
        "sms.messages_per_period",
        "tasks.max_open_tasks",
    ];

    private static readonly TemporaryTestDatabase Database = new(
        "sub_perf",
        () =>
            Environment.GetEnvironmentVariable("SUBSCRIPTION_DB_CONNECTION")
            ?? new ConfigurationBuilder()
                .AddUserSecrets("e4b1c9d2-7f3a-4a86-9b2d-subscription1")
                .Build()
                .GetConnectionString("Default")
            ?? throw new InvalidOperationException(
                "Set SUBSCRIPTION_DB_CONNECTION or the Api user-secrets to run this test."
            ),
        connection =>
        {
            using var db = NewContext(connection);
            db.Database.Migrate();
            // Los mismos sembradores de la base temporal de Subscription: los planes no vienen por migración.
            SubscriptionModuleCatalogSeeder
                .SeedAsync(db, new SubscriptionCatalogOptions(), NullLogger.Instance, CancellationToken.None)
                .GetAwaiter()
                .GetResult();
            SubscriptionPlanCatalogSeeder.SeedAsync(db, CancellationToken.None).GetAwaiter().GetResult();
        }
    );

    public async Task InitializeAsync()
    {
        SubscriptionPlan plan;
        await using (var db = NewContext(Database.ConnectionString))
            plan = await db.Plans.AsNoTracking().Include(p => p.Versions).OrderBy(p => p.Id).FirstAsync();

        for (var start = 0; start < Offices; start += 1_000)
        {
            await using var db = NewContext(Database.ConnectionString);
            db.ChangeTracker.AutoDetectChangesEnabled = false;
            for (var i = start; i < start + 1_000; i++)
            {
                var tenantId = TenantOf(i);
                if (i % 10 != 0)
                    db.Subscriptions.Add(
                        TenantSubscription
                            .ActivateImmediately(
                                tenantId,
                                plan,
                                plan.Versions.First(),
                                BillingCycle.Monthly,
                                Now.AddDays(-1),
                                Now.AddDays(29),
                                Guid.Empty,
                                Now
                            )
                            .Value
                    );
                db.EntitlementSnapshots.Add(Snapshot(tenantId, plan));
            }

            await db.SaveChangesAsync();
        }

        await using var connection = new SqlConnection(Database.ConnectionString);
        await connection.OpenAsync();
        await using var command = connection.CreateCommand();
        command.CommandTimeout = 600;
        command.CommandText = """
            WITH t AS (
              SELECT TOP (@offices) ROW_NUMBER() OVER (ORDER BY (SELECT NULL)) - 1 AS i
              FROM sys.all_objects a CROSS JOIN sys.all_objects b),
            k AS (SELECT value AS [Key] FROM STRING_SPLIT(@keys, ',')),
            m AS (SELECT TOP (6) ROW_NUMBER() OVER (ORDER BY (SELECT NULL)) + 6 AS [Month] FROM sys.all_objects)
            INSERT INTO [TenantUsageSummaries] (
              [Id], [TenantId], [Key], [PeriodKey], [PeriodStartUtc], [PeriodEndUtc], [Used], [Reserved], [Sequence],
              [MeasuredAtUtc])
            SELECT NEWID(), CAST(CONCAT('c0000000-0000-0000-0000-', RIGHT(CONCAT('000000000000', t.i), 12)) AS uniqueidentifier),
              k.[Key], CONCAT('2026-', RIGHT(CONCAT('0', m.[Month]), 2)), DATEFROMPARTS(2026, m.[Month], 1), NULL,
              (t.i * 37 + m.[Month] * 11) % 120, 0, 1, @now
            FROM t CROSS JOIN k CROSS JOIN m;
            UPDATE STATISTICS [TenantUsageSummaries];
            """;
        command.Parameters.AddWithValue("@offices", Offices);
        command.Parameters.AddWithValue("@keys", string.Join(',', GlobalUsageKeys.Ranked.Concat(OtherKeys)));
        command.Parameters.AddWithValue("@now", Now);
        await command.ExecuteNonQueryAsync();
    }

    public Task DisposeAsync() => Task.CompletedTask;

    [Fact(Timeout = 600_000)]
    public async Task Global_usage_and_near_limit_stay_fast_with_ten_thousand_offices()
    {
        var slow = new List<string>();

        await MeasureAsync(
            "GET /admin/subscription/usage",
            "9 claves + ranking",
            async db =>
            {
                var result = await GetGlobalUsageHandler.Handle(
                    new GetGlobalUsageQuery(),
                    new QuotaUsageAcrossTenants(db),
                    CancellationToken.None
                );
                Assert.True(result.IsSuccess, result.IsFailure ? result.Error.Message : null);
                Assert.Equal(Offices - Offices / 10, result.Value.Ranking.TotalCount);
            },
            slow
        );

        await MeasureAsync(
            "GET /admin/subscription/usage/near-limit",
            "una clave, umbral 80 %",
            async db =>
            {
                var result = await ListTenantsNearQuotaLimitHandler.Handle(
                    new ListTenantsNearQuotaLimitQuery(OtherKeys[0], 80),
                    new QuotaUsageAcrossTenants(db),
                    new QuotaEnforcementModeRepository(db),
                    CancellationToken.None
                );
                Assert.True(result.IsSuccess, result.IsFailure ? result.Error.Message : null);
                Assert.True(result.Value.TotalCount > 0);
            },
            slow
        );

        Assert.True(slow.Count == 0, "Listados lentos: " + string.Join("; ", slow));
    }

    private static async Task MeasureAsync(
        string listing,
        string name,
        Func<SubscriptionDbContext, Task> run,
        List<string> slow
    )
    {
        var median = await PlatformListTiming.MedianAsync(
            "Subscription",
            listing,
            name,
            async () =>
            {
                await using var db = NewContext(Database.ConnectionString);
                await run(db);
            }
        );
        if (median > BudgetMs)
            slow.Add($"{name}: {median:F0} ms");
    }

    private static Guid TenantOf(int i) => Guid.Parse($"c0000000-0000-0000-0000-{i:D12}");

    // Foto completa como en producción (todas las claves del registro), tope 100: el consumo sintético (0–119) deja
    // oficinas por encima del 80 %.
    private static TenantEntitlementSnapshot Snapshot(Guid tenantId, SubscriptionPlan plan) =>
        TenantEntitlementSnapshot
            .Rebuild(
                tenantId,
                0,
                plan.Code.Value,
                plan.Versions.First().Id,
                "Active",
                1,
                1,
                [
                    .. EntitlementKeyRegistry
                        .All.Select(d => d.Key)
                        .Concat(GlobalUsageKeys.Ranked)
                        .Concat(OtherKeys)
                        .Distinct(StringComparer.Ordinal)
                        .Select(key => new EntitlementEntry(
                            EntitlementKey.Create(key).Value,
                            EntitlementValueType.Int,
                            "100",
                            EntitlementStatus.Active,
                            EntitlementSource.Plan,
                            null
                        )),
                ],
                Now
            )
            .Value;

    private static SubscriptionDbContext NewContext(string connection) =>
        new(new DbContextOptionsBuilder<SubscriptionDbContext>().UseSqlServer(connection).Options, new NoTenant());

    private sealed class NoTenant : ITenantContext
    {
        public Guid TenantId => Guid.Empty;
        public bool HasTenant => false;

        public void SetTenant(Guid id) { }
    }
}
