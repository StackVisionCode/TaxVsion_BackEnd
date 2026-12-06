using TaxVision.Connectors.Application.Platform;
using TaxVision.Connectors.Tests.Sync;

namespace TaxVision.Connectors.Tests.Accounts;

/// <summary>Salud de buzones para la consola de plataforma: conteos y estados, nunca direcciones ni tokens.</summary>
public sealed class MailboxHealthQueryTests
{
    private static readonly string[] ForbiddenFragments =
    [
        "Email",
        "Address",
        "Token",
        "Secret",
        "Password",
        "Scope",
        "ClientId",
        "SubscriptionRef",
        "Topic",
        "DisplayName",
        "Name",
        "Reason",
    ];

    [Theory]
    [InlineData(typeof(MailboxHealthResponse))]
    [InlineData(typeof(MailboxHealthTotals))]
    [InlineData(typeof(MailboxHealthTenantRow))]
    [InlineData(typeof(TenantMailboxHealthItem))]
    [InlineData(typeof(TenantMailboxHealthResponse))]
    public void Has_no_addresses_or_tokens(Type dto)
    {
        var leaks = dto.GetProperties()
            .Select(property => property.Name)
            .Where(name => ForbiddenFragments.Any(fragment => name.Contains(fragment, StringComparison.Ordinal)))
            .ToList();

        Assert.Empty(leaks);
    }

    [Fact]
    public async Task Marks_tenants_without_the_email_module_as_paused()
    {
        var tenantId = Guid.NewGuid();
        var reader = new FixedReader([new MailboxHealthCounts(tenantId, 2, 2, 0, 0, 0, 0)]);

        var response = await GetMailboxHealthHandler.Handle(
            new GetMailboxHealthQuery(),
            reader,
            FakeTenantEntitlementModulesReader.WithoutEmail,
            TimeProvider.System,
            CancellationToken.None
        );

        var row = Assert.Single(response.Tenants);
        Assert.True(row.SyncPausedForMissingModule);
        Assert.Equal(1, response.Totals.TenantsPausedForMissingModule);
    }

    [Fact]
    public async Task Tenants_with_the_module_are_not_paused_and_totals_add_up()
    {
        var reader = new FixedReader([
            new MailboxHealthCounts(Guid.NewGuid(), 3, 1, 2, 1, 1, 0),
            new MailboxHealthCounts(Guid.NewGuid(), 1, 0, 1, 0, 0, 1),
        ]);

        var response = await GetMailboxHealthHandler.Handle(
            new GetMailboxHealthQuery(),
            reader,
            FakeTenantEntitlementModulesReader.Unrestricted,
            TimeProvider.System,
            CancellationToken.None
        );

        Assert.All(response.Tenants, row => Assert.False(row.SyncPausedForMissingModule));
        Assert.Equal(4, response.Totals.Mailboxes);
        Assert.Equal(3, response.Totals.Errored);
        Assert.Equal(1, response.Totals.RefreshFailed);
        Assert.Equal(1, response.Totals.WatchExpired);
        Assert.Equal(1, response.Totals.WatchFailed);
    }

    private sealed class FixedReader(IReadOnlyList<MailboxHealthCounts> counts) : IMailboxHealthReader
    {
        public Task<IReadOnlyList<MailboxHealthCounts>> CountByTenantAsync(DateTime nowUtc, CancellationToken ct) =>
            Task.FromResult(counts);

        public Task<IReadOnlyList<TenantMailboxHealthItem>> ListForTenantAsync(
            Guid tenantId,
            DateTime nowUtc,
            CancellationToken ct
        ) => Task.FromResult<IReadOnlyList<TenantMailboxHealthItem>>([]);
    }
}
