using TaxVision.Subscription.Application.Admin.Queries;
using TaxVision.Subscription.Domain.Entitlements;
using TaxVision.Subscription.Domain.Subscriptions;
using TaxVision.Subscription.Domain.ValueObjects;
using TaxVision.Subscription.Infrastructure.Persistence.Repositories;

namespace TaxVision.Subscription.Tests.Integration;

/// <summary>V2-F6-L07 contra SQL Server: los filtros, el total y los listados globales se traducen y cruzan oficinas.</summary>
public sealed class CommercialListingReaderIntegrationTests : IAsyncLifetime
{
    private readonly SubscriptionIntegrationDb _db = new();
    private static readonly DateTime Now = DateTime.UtcNow;

    public Task InitializeAsync() => Task.CompletedTask;

    public Task DisposeAsync() => _db.CleanupAsync();

    [Fact]
    public async Task Filters_overrides_and_lists_active_discounts_with_total()
    {
        await using (var seed = _db.NewContext())
        {
            var repo = new TenantEntitlementOverrideRepository(seed);
            await repo.AddAsync(Grant("seats.max", Now.AddDays(5)));
            await repo.AddAsync(Grant("storage.max_bytes", null, EntitlementValueType.Long));
            await seed.SaveChangesAsync();
        }

        var subscription = await _db.SeedActiveSubscriptionAsync();
        await using (var db = _db.NewContext())
        {
            var stored = await db.Subscriptions.FindAsync(subscription.Id);
            var terms = SubscriptionDiscountTerms
                .Create(
                    DiscountSource.Admin,
                    null,
                    1500,
                    null,
                    null,
                    DiscountDuration.Forever,
                    null,
                    DiscountAppliesTo.Base,
                    null,
                    "Retention deal",
                    Now
                )
                .Value;
            Assert.True(stored!.GrantDiscount(terms, false, Guid.Empty, Now).IsSuccess);
            stored.ClearDomainEvents();
            await db.SaveChangesAsync();
        }

        await using var read = _db.NewContext();
        var reader = new CommercialListingReader(read);

        var (expiring, expiringTotal) = await reader.SearchOverridesAsync(
            new EntitlementOverrideFilter(Now.AddDays(10), null, _db.TenantId),
            1,
            10
        );
        Assert.Equal(1, expiringTotal);
        Assert.Equal("seats.max", Assert.Single(expiring).Key);

        var (byKey, _) = await reader.SearchOverridesAsync(
            new EntitlementOverrideFilter(null, "storage.max_bytes", _db.TenantId),
            1,
            10
        );
        Assert.Null(Assert.Single(byKey).ExpiresAtUtc);

        var (discounts, discountTotal) = await reader.ListActiveDiscountsAsync(Now.AddMinutes(1), 1, 100);
        Assert.True(discountTotal >= 1);
        Assert.Contains(discounts, d => d.TenantId == _db.TenantId && d.PercentBasisPoints == 1500);

        // Las demás consultas traducen a SQL sin error.
        await reader.ListPriceMigrationsAsync(1, 5);
        await reader.ListCatalogRevisionsAsync(1, 5);
        await reader.ListSubscriberMigrationsAsync(subscription.PlanId, 1, 5);
        Assert.Equal(0, await reader.CountActiveAddOnPurchasesAsync(Guid.NewGuid()));
    }

    private TenantEntitlementOverride Grant(
        string key,
        DateTime? expiresAtUtc,
        EntitlementValueType type = EntitlementValueType.Int
    ) =>
        TenantEntitlementOverride
            .Grant(_db.TenantId, EntitlementKey.Create(key).Value, type, "10", "r", expiresAtUtc, Guid.Empty, Now)
            .Value;
}
