using BuildingBlocks.Tenancy;
using Microsoft.EntityFrameworkCore;
using TaxVision.Connectors.Domain.Accounts;
using TaxVision.Connectors.Domain.Shared;
using TaxVision.Connectors.Domain.Watch;
using TaxVision.Connectors.Infrastructure.Persistence;
using TaxVision.Connectors.Infrastructure.Persistence.Queries;

namespace TaxVision.Connectors.Tests.Integration;

/// <summary>
/// Salud de buzones contra SQL real, en base temporal: refresh caducado, watch vencido y fallido, cross-tenant y sin
/// contar los desconectados.
/// </summary>
[Collection(ConnectorsJobHost.Collection)]
public sealed class MailboxHealthReaderIntegrationTests
{
    private readonly Guid _tenantId = Guid.NewGuid();

    [Fact(Timeout = 120_000)]
    public async Task Counts_refresh_failures_and_expired_watches_per_tenant()
    {
        var now = DateTime.UtcNow;
        var expiredGrant = await SeedAsync(now, refreshFailed: true, watchExpiresIn: TimeSpan.FromHours(12));
        var expiredWatch = await SeedAsync(now, refreshFailed: false, watchExpiresIn: TimeSpan.FromHours(1));
        await SeedAsync(now, refreshFailed: false, watchExpiresIn: TimeSpan.FromHours(12), disconnected: true);

        await using var db = NewContext();
        var reader = new MailboxHealthReader(db);

        // El watch de una hora ya venció a las dos horas.
        var later = now.AddHours(2);
        var counts = Assert.Single(await reader.CountByTenantAsync(later, default), c => c.TenantId == _tenantId);
        Assert.Equal(2, counts.Mailboxes);
        Assert.Equal(2, counts.Active);
        Assert.Equal(1, counts.RefreshFailed);
        Assert.Equal(1, counts.WatchExpired);

        var mailboxes = await reader.ListForTenantAsync(_tenantId, later, default);
        Assert.Equal(2, mailboxes.Count);
        Assert.Equal("Expired", Assert.Single(mailboxes, m => m.AccountId == expiredGrant).OAuthStatus);
        Assert.Equal("Expired", Assert.Single(mailboxes, m => m.AccountId == expiredWatch).WatchStatus);
    }

    private async Task<Guid> SeedAsync(
        DateTime now,
        bool refreshFailed,
        TimeSpan watchExpiresIn,
        bool disconnected = false
    )
    {
        var account = TenantEmailAccount
            .Create(_tenantId, $"{Guid.NewGuid():N}@example.test", ProviderCode.Gmail, Guid.NewGuid(), now)
            .Value;
        account.MarkConnected(now);
        account.Activate(now);
        if (disconnected)
            account.Disconnect(now);

        var connection = OAuthConnection.Create(account.Id, ProviderCode.Gmail, "client", "scope-a", now).Value;
        var access = EncryptedSecret.Create(new byte[] { 1 }, new byte[12], new byte[16], 1).Value;
        var refresh = EncryptedSecret.Create(new byte[] { 2 }, new byte[12], new byte[16], 1).Value;
        connection.AttachToken(OAuthToken.Create(connection.Id, access, refresh, now.AddHours(1), now).Value);
        if (refreshFailed)
            Assert.True(connection.MarkExpired().IsSuccess);

        var watch = ProviderWatchSubscription
            .Create(account.Id, ProviderCode.Gmail, "history-1", "topic", now.Add(watchExpiresIn), now)
            .Value;

        await using var db = NewContext();
        db.TenantEmailAccounts.Add(account);
        db.OAuthConnections.Add(connection);
        db.ProviderWatchSubscriptions.Add(watch);
        await db.SaveChangesAsync();
        return account.Id;
    }

    private static ConnectorsDbContext NewContext() =>
        new(
            new DbContextOptionsBuilder<ConnectorsDbContext>()
                .UseSqlServer(ConnectorsIntegrationDatabase.ConnectionString)
                .Options,
            new NoTenant()
        );

    private sealed class NoTenant : ITenantContext
    {
        public Guid TenantId => Guid.Empty;
        public bool HasTenant => false;

        public void SetTenant(Guid id) { }
    }
}
