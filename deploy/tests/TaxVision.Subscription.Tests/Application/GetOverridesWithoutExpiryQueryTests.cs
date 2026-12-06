using TaxVision.Subscription.Application.Entitlements;
using TaxVision.Subscription.Application.Entitlements.Queries;
using TaxVision.Subscription.Domain.Entitlements;
using TaxVision.Subscription.Domain.ValueObjects;
using TaxVision.Subscription.Tests.TestDoubles;

namespace TaxVision.Subscription.Tests.Application;

/// <summary>F11: el PlatformAdmin lista las excepciones que nunca vencen, de todas las oficinas, para revisarlas.</summary>
public sealed class GetOverridesWithoutExpiryQueryTests
{
    [Fact]
    public async Task Lists_the_overrides_without_expiry_with_their_reason_and_author()
    {
        var author = Guid.NewGuid();
        var forever = Grant("email.max_connected_mailboxes", "8", expires: null, author);
        var reads = new FakeOverridesAcrossTenants(forever);

        var result = await GetOverridesWithoutExpiryHandler.Handle(
            new GetOverridesWithoutExpiryQuery(Take: 50),
            reads,
            new FakeUnitOfWork(),
            new CapturingMessageBus(),
            CancellationToken.None
        );

        var item = Assert.Single(result.Value);
        Assert.Equal(
            (forever.TenantId, "email.max_connected_mailboxes", "8", "Big office", author),
            (item.TenantId, item.Key, item.Value, item.Reason, item.GrantedBy)
        );
        Assert.Equal(50, reads.LastTake);
    }

    [Theory]
    [InlineData(0, 1)]
    [InlineData(5000, 500)]
    public async Task The_page_size_is_bounded(int asked, int used)
    {
        var reads = new FakeOverridesAcrossTenants();

        await GetOverridesWithoutExpiryHandler.Handle(
            new GetOverridesWithoutExpiryQuery(asked),
            reads,
            new FakeUnitOfWork(),
            new CapturingMessageBus(),
            CancellationToken.None
        );

        Assert.Equal(used, reads.LastTake);
    }

    private static TenantEntitlementOverride Grant(string key, string value, DateTime? expires, Guid author) =>
        TenantEntitlementOverride
            .Grant(
                Guid.NewGuid(),
                EntitlementKey.Create(key).Value,
                EntitlementValueType.Int,
                value,
                "Big office",
                expires,
                author,
                DateTime.UtcNow
            )
            .Value;

    private sealed class FakeOverridesAcrossTenants(params TenantEntitlementOverride[] items)
        : IEntitlementOverridesAcrossTenants
    {
        public int LastTake { get; private set; }

        public Task<IReadOnlyList<TenantEntitlementOverride>> ListWithoutExpiryAsync(
            int take,
            CancellationToken ct = default
        )
        {
            LastTake = take;
            return Task.FromResult<IReadOnlyList<TenantEntitlementOverride>>(
                items.Where(i => i.ExpiresAtUtc is null).Take(take).ToList()
            );
        }
    }
}
