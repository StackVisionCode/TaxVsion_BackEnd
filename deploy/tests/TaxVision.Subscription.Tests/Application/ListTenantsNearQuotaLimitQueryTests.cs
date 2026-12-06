using BuildingBlocks.Tenancy;
using TaxVision.Subscription.Application.Abstractions;
using TaxVision.Subscription.Application.Admin.Queries;
using TaxVision.Subscription.Application.Quotas;
using TaxVision.Subscription.Domain.AddOns;
using TaxVision.Subscription.Domain.Entitlements;
using TaxVision.Subscription.Domain.Quotas;
using TaxVision.Subscription.Domain.ValueObjects;
using TaxVision.Subscription.Tests.TestDoubles;

namespace TaxVision.Subscription.Tests.Application;

/// <summary>V2-F6-L19: oficinas cerca de su tope en una clave de cupo vendible. Solo lectura.</summary>
public sealed class ListTenantsNearQuotaLimitQueryTests
{
    private const string Key = "clients.max_portal_accounts";

    [Fact]
    public async Task Returns_offices_at_or_above_threshold()
    {
        var near = Guid.NewGuid();
        var usage = new FakeQuotaUsage(new(near, 85, "100"), new(Guid.NewGuid(), 50, "100"));
        var modes = new InMemoryQuotaModes().With(Key, QuotaEnforcementState.Enforce);

        var at80 = await ListAsync(usage, modes, threshold: 80);
        var at90 = await ListAsync(usage, modes, threshold: 90);

        var row = Assert.Single(at80.Value.Items);
        Assert.Equal((near, 85L, 100L, 85m, "Enforce"), (row.TenantId, row.Used, row.Limit, row.Percent, row.Mode));
        Assert.Empty(at90.Value.Items);
    }

    [Fact]
    public async Task Excludes_unlimited_and_off_keys()
    {
        var usage = new FakeQuotaUsage(new(Guid.NewGuid(), 999, "unlimited"), new(Guid.NewGuid(), 99, "100"));

        var measured = await ListAsync(usage, new InMemoryQuotaModes().With(Key, QuotaEnforcementState.Measure), 80);
        var off = await ListAsync(usage, new InMemoryQuotaModes().With(Key, QuotaEnforcementState.Off), 80);

        Assert.Equal(99L, Assert.Single(measured.Value.Items).Used);
        Assert.Empty(off.Value.Items);
        Assert.Equal(0, off.Value.TotalCount);
    }

    [Fact]
    public async Task Excludes_platform_tenant()
    {
        var usage = new FakeQuotaUsage(new TenantQuotaUsage(PlatformTenant.Id, 100, "100"));

        var result = await ListAsync(usage, new InMemoryQuotaModes().With(Key, QuotaEnforcementState.Enforce), 80);

        Assert.Empty(result.Value.Items);
    }

    [Fact]
    public async Task Caps_page_size_and_returns_total()
    {
        var rows = Enumerable.Range(0, 130).Select(i => new TenantQuotaUsage(Guid.NewGuid(), 90 + i % 10, "100"));
        var usage = new FakeQuotaUsage([.. rows]);

        var result = await ListTenantsNearQuotaLimitHandler.Handle(
            new ListTenantsNearQuotaLimitQuery(Key, 80, Page: 1, PageSize: 500),
            usage,
            new InMemoryQuotaModes().With(Key, QuotaEnforcementState.Enforce),
            CancellationToken.None
        );

        Assert.Equal(AdminPaging.MaxPageSize, result.Value.Items.Count);
        Assert.Equal(130, result.Value.TotalCount);
        // Las más cerca del tope primero.
        Assert.Equal(99L, result.Value.Items[0].Used);
    }

    [Fact]
    public async Task Rejects_keys_that_are_not_sold()
    {
        var result = await ListTenantsNearQuotaLimitHandler.Handle(
            new ListTenantsNearQuotaLimitQuery("module.email", 80),
            new FakeQuotaUsage(),
            new InMemoryQuotaModes(),
            CancellationToken.None
        );

        Assert.Equal("Quota.KeyNotSellable", result.Error.Code);
    }

    private static Task<BuildingBlocks.Results.Result<BuildingBlocks.Common.PagedResult<TenantNearQuotaLimitResponse>>> ListAsync(
        FakeQuotaUsage usage,
        InMemoryQuotaModes modes,
        int threshold
    ) =>
        ListTenantsNearQuotaLimitHandler.Handle(
            new ListTenantsNearQuotaLimitQuery(Key, threshold),
            usage,
            modes,
            CancellationToken.None
        );

    private sealed class FakeQuotaUsage(params TenantQuotaUsage[] rows) : IQuotaUsageAcrossTenants
    {
        public Task<IReadOnlyList<TenantQuotaUsage>> ListLatestUsageAsync(string key, CancellationToken ct = default) =>
            Task.FromResult<IReadOnlyList<TenantQuotaUsage>>(rows);

        public async Task<IReadOnlyDictionary<string, IReadOnlyList<TenantKeyUsage>>> ListLatestUsedAsync(
            IReadOnlyCollection<string> keys,
            CancellationToken ct = default
        )
        {
            var result = new Dictionary<string, IReadOnlyList<TenantKeyUsage>>(StringComparer.Ordinal);
            foreach (var requested in keys)
                result[requested] = (await ListLatestUsageAsync(requested, ct))
                    .Select(r => new TenantKeyUsage(r.TenantId, r.Used))
                    .ToList();
            return result;
        }

        public async Task<IReadOnlyDictionary<Guid, string?>> ListEffectiveValuesAsync(
            string requested,
            IReadOnlyCollection<Guid> tenantIds,
            CancellationToken ct = default
        ) =>
            (await ListLatestUsageAsync(requested, ct))
                .Where(r => tenantIds.Contains(r.TenantId))
                .ToDictionary(r => r.TenantId, r => r.EffectiveValue);
    }
}

public sealed class ListQuotaEnforcementModesQueryTests
{
    [Fact]
    public async Task Counts_add_ons_on_sale_per_key()
    {
        var published = QuotaPack("portal_pack_a", "clients.max_portal_accounts", publish: true);
        var another = QuotaPack("portal_pack_b", "clients.max_portal_accounts", publish: true);
        var draft = QuotaPack("portal_pack_c", "clients.max_portal_accounts", publish: false);
        var modes = new InMemoryQuotaModes()
            .With("clients.max_portal_accounts", QuotaEnforcementState.Enforce)
            .With("storage.max_bytes", QuotaEnforcementState.Measure);

        var result = await ListQuotaEnforcementModesHandler.Handle(
            new ListQuotaEnforcementModesQuery(),
            modes,
            new FakeAddOnDefinitionRepository(published, another, draft),
            CancellationToken.None
        );

        Assert.Equal(2, result.Single(row => row.Key == "clients.max_portal_accounts").AddOnsOnSaleCount);
        Assert.Equal(0, result.Single(row => row.Key == "storage.max_bytes").AddOnsOnSaleCount);
    }

    private static AddOnDefinition QuotaPack(string code, string key, bool publish)
    {
        var now = DateTime.UtcNow;
        var definition = AddOnDefinition
            .Create(AddOnCode.Create(code).Value, code, code, "quota", true, [BillingCycle.Monthly], Guid.Empty, now)
            .Value;
        definition.AddPriceTier(
            AddOnPriceTier.Create(definition.Id, BillingCycle.Monthly, 1, null, Money.Create(9m, "USD").Value).Value
        );
        definition.AddEntitlementDefinition(
            AddOnEntitlementDefinition
                .Create(
                    definition.Id,
                    EntitlementKey.Create(key).Value,
                    EntitlementValueType.Int,
                    "10",
                    AddOnMergeStrategy.Sum
                )
                .Value
        );
        if (publish)
            definition.Publish(Guid.Empty, now);
        return definition;
    }
}
