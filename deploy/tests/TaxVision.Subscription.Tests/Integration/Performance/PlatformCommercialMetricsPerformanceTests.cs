extern alias BbTesting;

using BbTesting::TaxVision.BuildingBlocks.Testing.Integration;
using BuildingBlocks.Tenancy;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging.Abstractions;
using TaxVision.Subscription.Application.Admin.Queries;
using TaxVision.Subscription.Domain.AddOns;
using TaxVision.Subscription.Domain.Plans;
using TaxVision.Subscription.Domain.Subscriptions;
using TaxVision.Subscription.Domain.ValueObjects;
using TaxVision.Subscription.Infrastructure.Configuration;
using TaxVision.Subscription.Infrastructure.Persistence;
using TaxVision.Subscription.Infrastructure.Persistence.Repositories;
using TaxVision.Testing.PlatformAuthorization;

namespace TaxVision.Subscription.Tests.Integration.Performance;

/// <summary>
/// V2-F9 (revisión preproducción §3): las métricas comerciales con el MRR contratado con 10 000 oficinas sintéticas
/// (nueve de cada diez activas, una de cada tres con un add-on) en una base temporal propia. Meta: menos de 2 s.
/// </summary>
[Trait("Category", "Performance")]
public sealed class PlatformCommercialMetricsPerformanceTests : IAsyncLifetime
{
    private const int Offices = 10_000;
    private const double BudgetMs = 2_000;
    private static readonly DateTime Now = new(2026, 12, 1, 0, 0, 0, DateTimeKind.Utc);

    private static readonly TemporaryTestDatabase Database = new(
        "sub_mrr",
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
            SubscriptionModuleCatalogSeeder
                .SeedAsync(db, new SubscriptionCatalogOptions(), NullLogger.Instance, CancellationToken.None)
                .GetAwaiter()
                .GetResult();
            SubscriptionPlanCatalogSeeder.SeedAsync(db, CancellationToken.None).GetAwaiter().GetResult();
            SubscriptionAddOnCatalogSeeder.SeedAsync(db, CancellationToken.None).GetAwaiter().GetResult();
        }
    );

    public async Task InitializeAsync()
    {
        SubscriptionPlan plan;
        AddOnDefinition addOn;
        await using (var db = NewContext(Database.ConnectionString))
        {
            plan = await db.Plans.AsNoTracking().Include(p => p.Versions).OrderBy(p => p.Id).FirstAsync();
            addOn = await db.AddOnDefinitions.AsNoTracking().OrderBy(a => a.Id).FirstAsync();
        }

        var version =
            plan.Versions.FirstOrDefault(v => v.Status == PlanVersionStatus.Published) ?? plan.Versions.First();
        for (var start = 0; start < Offices; start += 1_000)
        {
            await using var db = NewContext(Database.ConnectionString);
            db.ChangeTracker.AutoDetectChangesEnabled = false;
            for (var i = start; i < start + 1_000; i++)
            {
                var tenantId = Guid.Parse($"d0000000-0000-0000-0000-{i:D12}");
                var subscription = TenantSubscription
                    .ActivateImmediately(
                        tenantId,
                        plan,
                        version,
                        i % 4 == 0 ? BillingCycle.Yearly : BillingCycle.Monthly,
                        Now.AddDays(-1 - i % 300),
                        Now.AddDays(29),
                        Guid.Empty,
                        Now.AddDays(-1 - i % 300)
                    )
                    .Value;
                // Una de cada diez queda cerrada: cuenta en los movimientos, no en el MRR.
                if (i % 10 == 0)
                    subscription.CancelImmediately("perf", Guid.Empty, Now.AddDays(-i % 200));
                db.Subscriptions.Add(subscription);

                if (i % 3 == 0)
                    db.TenantAddOns.Add(
                        TenantAddOn
                            .Purchase(
                                tenantId,
                                addOn,
                                1,
                                Money.FromCents(1_500, "USD"),
                                BillingCycle.Monthly,
                                autoRenew: true,
                                Guid.Empty,
                                Now.AddDays(-1)
                            )
                            .Value
                    );
            }

            await db.SaveChangesAsync();
        }
    }

    public Task DisposeAsync() => Task.CompletedTask;

    [Fact(Timeout = 600_000)]
    public async Task Commercial_metrics_with_contracted_mrr_stay_under_two_seconds()
    {
        var median = await PlatformListTiming.MedianAsync(
            "Subscription",
            "GET /admin/subscription/metrics/commercial",
            "12 meses + MRR contratado",
            async () =>
            {
                await using var db = NewContext(Database.ConnectionString);
                var result = await GetCommercialMetricsHandler.Handle(
                    new GetCommercialMetricsQuery(12),
                    new CommercialMetricsReader(db),
                    new FixedClock(Now),
                    CancellationToken.None
                );
                Assert.True(result.IsSuccess, result.IsFailure ? result.Error.Message : null);
                Assert.Equal(Offices, result.Value.SubscriptionsByStatus.Sum(s => s.Count));
                Assert.True(Assert.Single(result.Value.ContractedMrr).PayingOffices > 0);
            }
        );

        Assert.True(median <= BudgetMs, $"Métricas comerciales: {median:F0} ms (meta {BudgetMs:F0} ms).");
    }

    private static SubscriptionDbContext NewContext(string connection) =>
        new(new DbContextOptionsBuilder<SubscriptionDbContext>().UseSqlServer(connection).Options, new NoTenant());

    private sealed class FixedClock(DateTime nowUtc) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => new(nowUtc);
    }

    private sealed class NoTenant : ITenantContext
    {
        public Guid TenantId => Guid.Empty;
        public bool HasTenant => false;

        public void SetTenant(Guid id) { }
    }
}
