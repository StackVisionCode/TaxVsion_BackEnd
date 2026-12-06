using BuildingBlocks.Tenancy;
using TaxVision.Subscription.Application.Admin.Queries;
using TaxVision.Subscription.Application.Quotas;

namespace TaxVision.Subscription.Tests.Application;

/// <summary>V2-F8-L11: uso global por clave desde el libro de cuota. Solo metadatos de la oficina como cliente.</summary>
public sealed class GlobalUsageQueryTests
{
    private const string Signatures = "signature.requests_per_period";

    [Fact]
    public async Task Ranks_by_key_without_customer_data()
    {
        var top = Guid.NewGuid();
        var second = Guid.NewGuid();
        var usage = new FakeQuotaUsage(
            Signatures,
            new(second, 40, "100"),
            new(top, 90, "unlimited"),
            new(PlatformTenant.Id, 999, "100")
        );

        var result = await GetGlobalUsageHandler.Handle(
            new GetGlobalUsageQuery(Signatures),
            usage,
            CancellationToken.None
        );

        Assert.True(result.IsSuccess);
        Assert.Equal(Signatures, result.Value.Key);
        Assert.Equal([top, second], result.Value.Ranking.Items.Select(r => r.TenantId));
        Assert.Equal([1, 2], result.Value.Ranking.Items.Select(r => r.Rank));
        var limited = result.Value.Ranking.Items[1];
        Assert.Equal((40L, 100L, 40m), (limited.Used, limited.Limit, limited.Percent));
        Assert.Null(result.Value.Ranking.Items[0].Limit);
        // Oficina de plataforma excluida del ranking y del total.
        var totals = result.Value.Keys.Single(k => k.Key == Signatures);
        Assert.Equal((2, 130L), (totals.TenantCount, totals.TotalUsed));

        AssertMetadataOnly(typeof(GlobalUsageResponse));
        AssertMetadataOnly(typeof(GlobalUsageKeyTotal));
        AssertMetadataOnly(typeof(GlobalUsageRankRow));
    }

    [Fact]
    public async Task Covers_every_ranked_key()
    {
        var result = await GetGlobalUsageHandler.Handle(
            new GetGlobalUsageQuery(),
            new FakeQuotaUsage(Signatures),
            CancellationToken.None
        );

        Assert.Equal(
            [
                "signature.requests_per_period",
                "communication.max_monthly_minutes",
                "communication.recording_minutes_per_period",
                "communication.transcript_minutes_per_period",
                "campaigns.push_recipients_per_period",
                "campaigns.inapp_recipients_per_period",
                "financial.documents_per_month",
                "email.max_connected_mailboxes",
                "storage.max_bytes",
            ],
            result.Value.Keys.Select(k => k.Key)
        );
        // Sin clave se ordena la primera.
        Assert.Equal(Signatures, result.Value.Key);
    }

    [Fact]
    public async Task Caps_page_size_and_returns_total()
    {
        var rows = Enumerable.Range(0, 130).Select(i => new TenantQuotaUsage(Guid.NewGuid(), i, null)).ToArray();

        var result = await GetGlobalUsageHandler.Handle(
            new GetGlobalUsageQuery(Signatures, Page: 2, PageSize: 500),
            new FakeQuotaUsage(Signatures, rows),
            CancellationToken.None
        );

        Assert.Equal(30, result.Value.Ranking.Items.Count);
        Assert.Equal(130, result.Value.Ranking.TotalCount);
        Assert.Equal(AdminPaging.MaxPageSize, result.Value.Ranking.Size);
        Assert.Equal(101, result.Value.Ranking.Items[0].Rank);
    }

    [Fact]
    public async Task Rejects_keys_outside_the_ranking()
    {
        var result = await GetGlobalUsageHandler.Handle(
            new GetGlobalUsageQuery("seats.max"),
            new FakeQuotaUsage(Signatures),
            CancellationToken.None
        );

        Assert.Equal("Usage.UnknownKey", result.Error.Code);
    }

    // Solo identificador de oficina, clave y números: nada que nombre a una persona o a un cliente.
    private static void AssertMetadataOnly(Type type)
    {
        string[] forbidden = ["name", "email", "phone", "address", "customer", "client", "user", "title", "file"];
        foreach (var property in type.GetProperties())
        {
            Assert.DoesNotContain(forbidden, f => property.Name.Contains(f, StringComparison.OrdinalIgnoreCase));
            if (property.PropertyType == typeof(string))
                Assert.Equal("Key", property.Name);
        }
    }

    private sealed class FakeQuotaUsage(string key, params TenantQuotaUsage[] rows) : IQuotaUsageAcrossTenants
    {
        public Task<IReadOnlyList<TenantQuotaUsage>> ListLatestUsageAsync(
            string requested,
            CancellationToken ct = default
        ) => Task.FromResult<IReadOnlyList<TenantQuotaUsage>>(requested == key ? rows : []);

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
