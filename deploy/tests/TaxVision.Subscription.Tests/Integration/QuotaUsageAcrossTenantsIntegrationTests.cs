using Microsoft.EntityFrameworkCore;
using TaxVision.Subscription.Domain.Entitlements;
using TaxVision.Subscription.Domain.Usage;
using TaxVision.Subscription.Domain.ValueObjects;
using TaxVision.Subscription.Infrastructure.Persistence.Repositories;

namespace TaxVision.Subscription.Tests.Integration;

/// <summary>V2-F6-L19 contra SQL Server: el consumo más reciente de la clave y el tope de la foto de cada oficina.</summary>
public sealed class QuotaUsageAcrossTenantsIntegrationTests : IAsyncLifetime
{
    private const string Key = "clients.max_portal_accounts";
    private readonly SubscriptionIntegrationDb _db = new();

    public Task InitializeAsync() => Task.CompletedTask;

    public async Task DisposeAsync()
    {
        await using var db = _db.NewContext();
        await db.UsageSummaries.IgnoreQueryFilters().Where(s => s.TenantId == _db.TenantId).ExecuteDeleteAsync();
        await _db.CleanupAsync();
    }

    [Fact]
    public async Task Reads_the_latest_usage_with_the_snapshot_limit()
    {
        var subscription = await _db.SeedActiveSubscriptionAsync();
        var now = DateTime.UtcNow;
        await using (var seed = _db.NewContext())
        {
            seed.UsageSummaries.Add(
                TenantUsageSummary
                    .Create(
                        _db.TenantId,
                        TenantUsageReading.Create(Key, "all", now.AddDays(-10), null, 85, 0, 1, now).Value
                    )
                    .Value
            );
            seed.EntitlementSnapshots.Add(
                TenantEntitlementSnapshot
                    .Rebuild(
                        _db.TenantId,
                        0,
                        subscription.PlanCode,
                        subscription.PlanVersionId,
                        "Active",
                        1,
                        1,
                        [
                            new EntitlementEntry(
                                EntitlementKey.Create(Key).Value,
                                EntitlementValueType.Int,
                                "100",
                                EntitlementStatus.Active,
                                EntitlementSource.Plan,
                                null
                            ),
                        ],
                        now
                    )
                    .Value
            );
            await seed.SaveChangesAsync();
        }

        await using var read = _db.NewContext();
        var rows = await new QuotaUsageAcrossTenants(read).ListLatestUsageAsync(Key);

        var row = Assert.Single(rows, r => r.TenantId == _db.TenantId);
        Assert.Equal((85L, "100"), (row.Used, row.EffectiveValue));

        // V2-F9-L02: uso global: consumo de varias claves sin topes y el tope solo de las oficinas pedidas.
        var used = await new QuotaUsageAcrossTenants(read).ListLatestUsedAsync([Key, "sms.messages_per_period"]);
        Assert.Equal(85L, Assert.Single(used[Key], r => r.TenantId == _db.TenantId).Used);
        Assert.DoesNotContain(used["sms.messages_per_period"], r => r.TenantId == _db.TenantId);
        var limits = await new QuotaUsageAcrossTenants(read).ListEffectiveValuesAsync(Key, [_db.TenantId]);
        Assert.Equal("100", Assert.Single(limits).Value);
    }
}
