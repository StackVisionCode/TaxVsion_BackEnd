using TaxVision.Subscription.Application.Abstractions;
using TaxVision.Subscription.Application.Billing.Queries;
using TaxVision.Subscription.Domain.Billing;

namespace TaxVision.Subscription.Tests.Application;

public sealed class GetBillingPreferenceHandlerTests
{
    private static readonly SavedCard Visa = new("visa", "4242", 12, 2034);

    [Fact]
    public async Task Automatic_billing_shows_the_saved_card()
    {
        var cards = new FakeCards(Visa);

        var response = await AskAsync(Preference(BillingMode.Automatic), cards);

        Assert.Equal(Visa, response.DefaultPaymentMethod);
        Assert.Equal("stripe", cards.AskedProvider);
    }

    [Fact]
    public async Task Without_automatic_billing_no_card_is_asked_for()
    {
        var cards = new FakeCards(Visa);

        Assert.Null((await AskAsync(Preference(BillingMode.Manual), cards)).DefaultPaymentMethod);
        Assert.Null((await AskAsync(null, cards)).DefaultPaymentMethod);
        Assert.Null(cards.AskedProvider);
    }

    private static TenantBillingPreference Preference(BillingMode mode) =>
        TenantBillingPreference
            .Choose(
                Guid.NewGuid(),
                mode,
                mode == BillingMode.Automatic ? "stripe" : null,
                Guid.NewGuid(),
                "I authorize automatic charges.",
                "203.0.113.5",
                null,
                3900,
                "USD",
                "Monthly",
                DateTime.UtcNow
            )
            .Value;

    private static async Task<BillingPreferenceResponse> AskAsync(TenantBillingPreference? stored, FakeCards cards) =>
        (
            await GetBillingPreferenceHandler.Handle(
                new GetBillingPreferenceQuery(Guid.NewGuid()),
                new FakeRepo(stored),
                cards,
                CancellationToken.None
            )
        ).Value;

    private sealed class FakeCards(SavedCard? card) : ISavedCardClient
    {
        public string? AskedProvider { get; private set; }

        public Task<SavedCard?> GetDefaultAsync(Guid tenantId, string providerCode, CancellationToken ct = default)
        {
            AskedProvider = providerCode;
            return Task.FromResult(card);
        }
    }

    private sealed class FakeRepo(TenantBillingPreference? stored) : ITenantBillingPreferenceRepository
    {
        public Task<TenantBillingPreference?> GetByTenantIdAsync(Guid tenantId, CancellationToken ct = default) =>
            Task.FromResult(stored);

        public Task AddAsync(TenantBillingPreference preference, CancellationToken ct = default) =>
            throw new NotSupportedException();
    }
}
