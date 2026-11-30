using BuildingBlocks.Caching;
using TaxVision.Subscription.Application.Usage;
using TaxVision.Subscription.Application.Usage.Queries;
using TaxVision.Subscription.Domain.Entitlements;
using TaxVision.Subscription.Domain.Usage;
using TaxVision.Subscription.Domain.ValueObjects;
using TaxVision.Subscription.Tests.TestDoubles;
using Xunit;

namespace TaxVision.Subscription.Tests.Application;

/// <summary>
/// <c>GET /subscriptions/me/usage</c>: por clave medible (cuota, capacidad, concurrencia) el estado, el límite y el
/// origen de la foto; el consumo solo de las claves que su dueño ya publica; el detalle comercial solo si se pide.
/// </summary>
public sealed class GetMyUsageHandlerTests
{
    private const string Minutes = "communication.max_monthly_minutes";
    private const string AiDocuments = "financial.documents_per_month";
    private static readonly Guid Tenant = Guid.NewGuid();

    [Fact]
    public async Task Lists_metered_keys_with_state_limit_and_source_and_skips_features()
    {
        var items = await HandleAsync(Snapshot(), new FakeTenantUsageSummaryRepository());

        Assert.Equal(["seats.max", Minutes, AiDocuments], items.Select(i => i.Key).ToArray());
        var seats = items[0];
        Assert.Equal("Capacity", seats.Kind);
        Assert.Equal("seat", seats.Unit);
        Assert.Equal("Limited", seats.Value.State);
        Assert.Equal(5, seats.Value.Limit);
        Assert.Equal("AddOn", seats.Source);
        Assert.Equal("Override", items[1].Source);
    }

    [Fact]
    public async Task Published_consumption_shows_used_reserved_remaining_and_reset()
    {
        var start = DateTime.UtcNow.AddDays(-3);
        var summaries = new FakeTenantUsageSummaryRepository(Summary(Minutes, start, start.AddMonths(1), 400, 50));

        var minutes = (await HandleAsync(Snapshot(), summaries)).Single(i => i.Key == Minutes);

        Assert.Equal(400, minutes.Used);
        Assert.Equal(50, minutes.Reserved);
        Assert.Equal(550, minutes.Remaining);
        Assert.Equal(start, minutes.PeriodStartUtc);
        Assert.Equal(start.AddMonths(1), minutes.ResetsAtUtc);
        Assert.NotNull(minutes.MeasuredAtUtc);
    }

    [Fact]
    public async Task A_key_nobody_publishes_has_no_consumption()
    {
        var documents = (await HandleAsync(Snapshot(), new FakeTenantUsageSummaryRepository())).Single(i =>
            i.Key == AiDocuments
        );

        Assert.Null(documents.Used);
        Assert.Null(documents.Reserved);
        Assert.Null(documents.Remaining);
        Assert.Null(documents.MeasuredAtUtc);
    }

    [Fact]
    public async Task A_summary_from_an_ended_period_reads_as_zero_in_the_new_one()
    {
        var oldStart = DateTime.UtcNow.AddMonths(-2);
        var summaries = new FakeTenantUsageSummaryRepository(Summary(Minutes, oldStart, oldStart.AddMonths(1), 990, 0));

        var minutes = (await HandleAsync(Snapshot(), summaries)).Single(i => i.Key == Minutes);

        Assert.Equal(0, minutes.Used);
        Assert.Equal(0, minutes.Reserved);
        Assert.Equal(1000, minutes.Remaining);
        Assert.Null(minutes.PeriodStartUtc);
        Assert.Null(minutes.ResetsAtUtc);
    }

    [Fact]
    public async Task Unlimited_has_no_remaining()
    {
        var snapshot = Snapshot(
            Entry(AiDocuments, EntitlementValueType.Int, "unlimited", EntitlementSource.Override, expiresAtUtc: null)
        );
        var start = DateTime.UtcNow.AddDays(-1);
        var summaries = new FakeTenantUsageSummaryRepository(Summary(AiDocuments, start, start.AddMonths(1), 30, 0));

        var documents = (await HandleAsync(snapshot, summaries)).Single(i => i.Key == AiDocuments);

        Assert.Equal("Unlimited", documents.Value.State);
        Assert.Null(documents.Value.Limit);
        Assert.Equal(30, documents.Used);
        Assert.Null(documents.Remaining);
    }

    [Fact]
    public async Task Without_billing_view_the_commercial_fields_do_not_travel()
    {
        var reader = new FakeCommercialReader();

        var items = await HandleAsync(Snapshot(), new FakeTenantUsageSummaryRepository(), commercial: false, reader);

        Assert.False(reader.Called);
        Assert.All(
            items,
            i =>
            {
                Assert.Null(i.PlanValue);
                Assert.Null(i.AddOnsValue);
                Assert.Null(i.OverrideExpiresAtUtc);
                Assert.Null(i.CanPurchaseMore);
                Assert.Null(i.PurchasableAddOnCodes);
            }
        );
    }

    [Fact]
    public async Task With_billing_view_the_breakdown_and_purchase_options_travel()
    {
        var reader = new FakeCommercialReader
        {
            Details = new Dictionary<string, UsageCommercialDetail>
            {
                ["seats.max"] = new("3", "2", ["addon.seats.extra"]),
            },
        };

        var items = await HandleAsync(Snapshot(), new FakeTenantUsageSummaryRepository(), commercial: true, reader);

        var seats = items.Single(i => i.Key == "seats.max");
        Assert.Equal("3", seats.PlanValue);
        Assert.Equal("2", seats.AddOnsValue);
        Assert.True(seats.CanPurchaseMore);
        Assert.Equal(["addon.seats.extra"], seats.PurchasableAddOnCodes);
        var minutes = items.Single(i => i.Key == Minutes);
        Assert.Equal(new DateTime(2027, 1, 1, 0, 0, 0, DateTimeKind.Utc), minutes.OverrideExpiresAtUtc);
        Assert.False(minutes.CanPurchaseMore);
        Assert.Empty(minutes.PurchasableAddOnCodes!);
    }

    [Fact]
    public async Task Without_a_snapshot_it_is_not_found()
    {
        var result = await GetMyUsageHandler.Handle(
            new GetMyUsageQuery(Tenant, IncludeCommercialDetail: false),
            new FakeSnapshotRepo(),
            new FakeTenantUsageSummaryRepository(),
            new FakeCommercialReader(),
            new NoCache(),
            CancellationToken.None
        );

        Assert.Equal("EntitlementSnapshot.NotFound", result.Error.Code);
    }

    private static async Task<IReadOnlyList<MyUsageItemResponse>> HandleAsync(
        TenantEntitlementSnapshot snapshot,
        FakeTenantUsageSummaryRepository summaries,
        bool commercial = false,
        FakeCommercialReader? reader = null
    )
    {
        var result = await GetMyUsageHandler.Handle(
            new GetMyUsageQuery(Tenant, commercial),
            new FakeSnapshotRepo(snapshot),
            summaries,
            reader ?? new FakeCommercialReader(),
            new NoCache(),
            CancellationToken.None
        );
        Assert.True(result.IsSuccess, result.IsFailure ? result.Error.Code : null);
        return result.Value;
    }

    private static TenantEntitlementSnapshot Snapshot(params EntitlementEntry[] overrides)
    {
        var entries = new Dictionary<string, EntitlementEntry>
        {
            ["seats.max"] = Entry("seats.max", EntitlementValueType.Int, "5", EntitlementSource.AddOn, null),
            ["module.documents"] = Entry(
                "module.documents",
                EntitlementValueType.Bool,
                "True",
                EntitlementSource.Plan,
                null
            ),
            [Minutes] = Entry(
                Minutes,
                EntitlementValueType.Int,
                "1000",
                EntitlementSource.Override,
                new DateTime(2027, 1, 1, 0, 0, 0, DateTimeKind.Utc)
            ),
            [AiDocuments] = Entry(AiDocuments, EntitlementValueType.Int, "10", EntitlementSource.Plan, null),
            ["communication.max_meeting_minutes"] = Entry(
                "communication.max_meeting_minutes",
                EntitlementValueType.Int,
                "60",
                EntitlementSource.Plan,
                null
            ),
        };
        foreach (var entry in overrides)
            entries[entry.Key.Value] = entry;

        return TenantEntitlementSnapshot
            .Rebuild(Tenant, 0, "starter", Guid.NewGuid(), "Active", 1, 0, entries.Values.ToList(), DateTime.UtcNow)
            .Value;
    }

    private static EntitlementEntry Entry(
        string key,
        EntitlementValueType type,
        string value,
        EntitlementSource source,
        DateTime? expiresAtUtc
    ) => new(EntitlementKey.Create(key).Value, type, value, EntitlementStatus.Active, source, expiresAtUtc);

    private static TenantUsageSummary Summary(string key, DateTime start, DateTime end, long used, long reserved) =>
        TenantUsageSummary
            .Create(
                Tenant,
                TenantUsageReading
                    .Create(key, start.ToString("yyyy-MM-dd"), start, end, used, reserved, 1, DateTime.UtcNow)
                    .Value
            )
            .Value;

    private sealed class FakeCommercialReader : IUsageCommercialDetailReader
    {
        public bool Called { get; private set; }

        public IReadOnlyDictionary<string, UsageCommercialDetail> Details { get; init; } =
            new Dictionary<string, UsageCommercialDetail>();

        public Task<IReadOnlyDictionary<string, UsageCommercialDetail>> ReadAsync(
            Guid tenantId,
            CancellationToken ct = default
        )
        {
            Called = true;
            return Task.FromResult(Details);
        }
    }

    private sealed class NoCache : ICacheService
    {
        public Task<T?> GetAsync<T>(string key, CancellationToken ct = default) => Task.FromResult(default(T));

        public Task SetAsync<T>(string key, T value, TimeSpan? ttl = null, CancellationToken ct = default) =>
            Task.CompletedTask;

        public Task RemoveAsync(string key, CancellationToken ct = default) => Task.CompletedTask;

        public Task<T> GetOrCreateAsync<T>(
            string key,
            Func<CancellationToken, Task<T>> factory,
            TimeSpan? ttl = null,
            CancellationToken ct = default
        ) => factory(ct);
    }
}
