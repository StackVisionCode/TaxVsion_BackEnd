using Microsoft.EntityFrameworkCore;
using TaxVision.Subscription.Infrastructure.Persistence.Repositories;
using TaxVision.Subscription.Tests.TestDoubles;

namespace TaxVision.Subscription.Tests.Integration;

/// <summary>V2-F6-L17 contra SQL Server: la migración siembra los topes y la versión sale del rowversion real.</summary>
public sealed class PeriodExtensionIntegrationTests
{
    [Fact]
    public async Task The_migration_seeds_the_commercial_caps()
    {
        await using var db = SubscriptionIntegrationDb.NewContext(Guid.Empty);

        var settings = await new PlatformCommercialSettingsRepository(db).GetAsync();

        Assert.NotNull(settings);
        Assert.True(settings!.MaxPeriodExtensionDays >= 1);
        Assert.InRange(settings.SalesDiscountCapPercent, 0, 100);
    }

    [Fact]
    public async Task Extending_with_the_stored_version_saves_and_a_stale_one_conflicts()
    {
        var plan = AddOnTestCatalog.PlanWith($"zpe{Guid.NewGuid():N}"[..12], ["documents"]);
        plan.ClearDomainEvents();
        var tenantId = Guid.NewGuid();
        var subscription = AddOnTestCatalog.ActiveSubscription(tenantId, plan);
        subscription.ClearDomainEvents();
        await using (var seed = SubscriptionIntegrationDb.NewContext(tenantId))
        {
            seed.Plans.Add(plan);
            seed.Subscriptions.Add(subscription);
            await seed.SaveChangesAsync();
        }

        await using var db = SubscriptionIntegrationDb.NewContext(tenantId);
        var stored = await db.Subscriptions.SingleAsync(s => s.TenantId == tenantId);
        var end = stored.CurrentPeriodEndUtc;
        var version = stored.Version;

        Assert.NotEqual(0, version);
        Assert.Equal(
            "Subscription.VersionConflict",
            stored.ExtendPeriod(5, 90, version + 1, Guid.Empty, DateTime.UtcNow).Error.Code
        );
        Assert.True(stored.ExtendPeriod(5, 90, version, Guid.Empty, DateTime.UtcNow).IsSuccess);
        stored.ClearDomainEvents();
        await db.SaveChangesAsync();

        await using var check = SubscriptionIntegrationDb.NewContext(tenantId);
        var reloaded = await check.Subscriptions.AsNoTracking().SingleAsync(s => s.TenantId == tenantId);
        Assert.Equal(end.AddDays(5), reloaded.CurrentPeriodEndUtc);
        Assert.NotEqual(version, reloaded.Version);
    }
}
