using BuildingBlocks.Tenancy;
using TaxVision.Auth.Domain.Users;
using TaxVision.Auth.Infrastructure.Persistence.Repositories;

namespace TaxVision.Auth.Tests.Integration;

/// <summary>SEC-04 contra SQL Server: las consultas del job de caducidad y los destinatarios de los avisos.</summary>
public sealed class BreakGlassAccountsQueryTests : IAsyncLifetime
{
    private static readonly DateTime Now = DateTime.UtcNow;
    private AuthTestDatabase _database = null!;

    public async Task InitializeAsync() => _database = await AuthTestDatabase.CreateAsync();

    public async Task DisposeAsync() => await _database.DisposeAsync();

    [Fact]
    public async Task Finds_expired_overdue_accounts_and_active_operators()
    {
        var expired = BreakGlass("expired@example.com", Now.AddHours(-5));
        var current = BreakGlass("current@example.com", Now.AddHours(-1));
        var overdue = BreakGlass("overdue@example.com", Now.AddHours(-30));
        Assert.True(overdue.ExpireBreakGlass(Now.AddHours(-26)).IsSuccess);
        var reviewed = BreakGlass("reviewed@example.com", Now.AddHours(-30));
        Assert.True(reviewed.ExpireBreakGlass(Now.AddHours(-26)).IsSuccess);
        Assert.True(reviewed.RecordBreakGlassReview(Guid.NewGuid(), Now.AddHours(-25)).IsSuccess);
        var normal = User.Register(
            PlatformTenant.Id,
            "Nora",
            "Normal",
            "normal@example.com",
            "hash",
            UserActorType.PlatformAdmin
        ).Value;

        await using (var db = _database.NewContext(PlatformTenant.Id))
        {
            db.Users.AddRange(expired, current, overdue, reviewed, normal);
            await db.SaveChangesAsync();
        }

        await using var read = _database.NewContext(PlatformTenant.Id);
        var accounts = new BreakGlassAccounts(read);

        Assert.Equal([expired.Id], await accounts.GetExpiredActiveAsync(Now, 10, CancellationToken.None));
        var overdueIds = await accounts.GetReviewOverdueAsync(Now, 10, CancellationToken.None);
        Assert.Equal([overdue.Id], overdueIds);
        Assert.Equal(
            new[] { expired.Id, current.Id, normal.Id }.Order(),
            (await accounts.GetActiveOperatorIdsAsync(CancellationToken.None)).Order()
        );

        var stored = await read.Users.FindAsync(current.Id);
        Assert.NotNull(stored);
        Assert.True(stored.IsBreakGlass);
        Assert.Equal(DateTimeKind.Utc, stored.BreakGlassExpiresAtUtc!.Value.Kind);
    }

    private static User BreakGlass(string email, DateTime activatedAtUtc) =>
        User.RegisterBreakGlass("Rescue", "Account", email, "hash", activatedAtUtc, User.BreakGlassMaxLifetime).Value;
}
