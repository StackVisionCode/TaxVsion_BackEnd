using BuildingBlocks.Messaging.SubscriptionIntegrationEvents;
using BuildingBlocks.Persistence;
using TaxVision.Signature.Application.Limits;
using TaxVision.Signature.Tests.Delivery;

namespace TaxVision.Signature.Tests.Quota;

/// <summary>La proyección del plan guarda <c>signature.requests_per_period</c> y el ancla del período.</summary>
public sealed class TenantEntitlementsChangedSignatureQuotaTests
{
    private static readonly Guid Tenant = Guid.NewGuid();
    private static readonly DateTime Anchor = new(2026, 3, 14, 5, 0, 0, DateTimeKind.Utc);

    [Theory]
    [InlineData("250", 250L)]
    [InlineData("0", 0L)]
    [InlineData("unlimited", null)]
    [InlineData("not-a-number", null)]
    public async Task The_value_is_projected_with_unlimited_as_no_limit(string raw, long? expected)
    {
        var limits = new InMemorySignatureLimits();

        await Project(limits, new Dictionary<string, string> { ["signature.requests_per_period"] = raw });

        var projection = (await limits.GetByTenantIdAsync(Tenant))!;
        Assert.Equal(expected, projection.RequestsPerPeriod);
        Assert.Equal(Anchor, projection.PeriodAnchorUtc);
    }

    [Fact]
    public async Task A_missing_key_takes_the_platform_value_unlimited()
    {
        var limits = new InMemorySignatureLimits();

        await Project(limits, new Dictionary<string, string>());

        Assert.Null((await limits.GetByTenantIdAsync(Tenant))!.RequestsPerPeriod);
    }

    private static Task Project(InMemorySignatureLimits limits, IReadOnlyDictionary<string, string> values) =>
        TenantEntitlementsChangedSignatureLimitsConsumer.Handle(
            new TenantEntitlementsChangedIntegrationEvent
            {
                TenantId = Tenant,
                RevisionNumber = 1,
                ChangedKeys = [],
                PlanCode = "pro",
                SubscriptionStatus = "Active",
                SeatCount = 1,
                AvailableSeatCount = 1,
                CurrentPeriodStartUtc = Anchor,
                EntitlementValues = values,
            },
            limits,
            new NoSaves(),
            new FixedCorrelation(),
            CancellationToken.None
        );

    private sealed class NoSaves : IUnitOfWork
    {
        public Task<int> SaveChangesAsync(CancellationToken ct = default) => Task.FromResult(1);
    }
}
