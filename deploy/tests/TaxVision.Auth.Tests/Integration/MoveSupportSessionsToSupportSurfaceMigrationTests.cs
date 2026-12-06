using BuildingBlocks.Tenancy;
using Microsoft.EntityFrameworkCore;
using TaxVision.Auth.Domain.Mfa;
using TaxVision.Auth.Domain.RefreshTokens;
using TaxVision.Auth.Domain.Sessions;
using TaxVision.Auth.Domain.Users;
using TaxVision.Auth.Infrastructure.Persistence;
using TaxVision.Auth.Infrastructure.Persistence.Migrations;

namespace TaxVision.Auth.Tests.Integration;

/// <summary>
/// Las sesiones abiertas de la app de soporte pasan de Mobile a SupportMobile (el operador no tiene que volver a
/// entrar), las de staff que quedaran pasan a CrmMobile y las del cliente no se tocan. La SQL corre en una transacción que se deshace.
/// </summary>
[Collection(PlatformOperatorsCollection.Name)]
public sealed class MoveSupportSessionsToSupportSurfaceMigrationTests
{
    [Fact]
    public async Task Operator_mobile_sessions_move_to_the_support_surface()
    {
        await using var db = NewContext();
        await using var transaction = await db.Database.BeginTransactionAsync();
        var operatorUser = await AddUserAsync(db, PlatformTenant.Id, UserActorType.PlatformAdmin);
        var token = await AddTokenAsync(db, operatorUser, SessionSurface.Mobile);
        var challenge = await AddChallengeAsync(db, operatorUser, SessionSurface.Mobile);

        await db.Database.ExecuteSqlRawAsync(MoveSupportSessionsToSupportSurface.UpSql);

        Assert.Equal(SessionSurface.SupportMobile, await SurfaceOfTokenAsync(db, token.Id));
        Assert.Equal(SessionSurface.SupportMobile, await SurfaceOfChallengeAsync(db, challenge.Id));
        await transaction.RollbackAsync();
    }

    [Fact]
    public async Task Leftover_staff_mobile_sessions_move_to_the_crm_surface()
    {
        await using var db = NewContext();
        await using var transaction = await db.Database.BeginTransactionAsync();
        var employee = await AddUserAsync(db, Guid.NewGuid(), UserActorType.TenantEmployee);
        var token = await AddTokenAsync(db, employee, SessionSurface.Mobile);

        await db.Database.ExecuteSqlRawAsync(MoveSupportSessionsToSupportSurface.UpSql);

        Assert.Equal(SessionSurface.CrmMobile, await SurfaceOfTokenAsync(db, token.Id));
        await transaction.RollbackAsync();
    }

    [Fact]
    public async Task Client_and_web_sessions_are_not_touched()
    {
        await using var db = NewContext();
        await using var transaction = await db.Database.BeginTransactionAsync();
        var client = await AddUserAsync(db, Guid.NewGuid(), UserActorType.CustomerPortal);
        var operatorUser = await AddUserAsync(db, PlatformTenant.Id, UserActorType.PlatformAdmin);
        var clientToken = await AddTokenAsync(db, client, SessionSurface.Mobile);
        var consoleToken = await AddTokenAsync(db, operatorUser, SessionSurface.Workspace);

        await db.Database.ExecuteSqlRawAsync(MoveSupportSessionsToSupportSurface.UpSql);

        Assert.Equal(SessionSurface.Mobile, await SurfaceOfTokenAsync(db, clientToken.Id));
        Assert.Equal(SessionSurface.Workspace, await SurfaceOfTokenAsync(db, consoleToken.Id));
        await transaction.RollbackAsync();
    }

    private static async Task<User> AddUserAsync(AuthDbContext db, Guid tenantId, UserActorType actor)
    {
        var user = User.Register(
            tenantId,
            "Session",
            "Owner",
            $"{Guid.NewGuid():N}@example.test",
            "hash",
            actor,
            actor == UserActorType.CustomerPortal ? Guid.NewGuid() : null
        ).Value;
        db.Users.Add(user);
        await db.SaveChangesAsync();
        return user;
    }

    private static async Task<RefreshToken> AddTokenAsync(AuthDbContext db, User user, SessionSurface surface)
    {
        var session = UserSession.Start(user.TenantId, user.Id, "Pixel", null, null, surface);
        var token = RefreshToken.Create(
            user.TenantId,
            user.Id,
            session.Id,
            Guid.NewGuid().ToString("N"),
            DateTime.UtcNow.AddDays(1),
            surface
        );
        db.UserSessions.Add(session);
        db.RefreshTokens.Add(token);
        await db.SaveChangesAsync();
        return token;
    }

    private static async Task<MfaChallenge> AddChallengeAsync(AuthDbContext db, User user, SessionSurface surface)
    {
        var challenge = MfaChallenge.Create(
            user.TenantId,
            user.Id,
            null,
            Guid.NewGuid().ToString("N"),
            null,
            TimeSpan.FromMinutes(5),
            surface
        );
        db.MfaChallenges.Add(challenge);
        await db.SaveChangesAsync();
        return challenge;
    }

    private static Task<SessionSurface> SurfaceOfTokenAsync(AuthDbContext db, Guid id) =>
        db
            .RefreshTokens.IgnoreQueryFilters()
            .AsNoTracking()
            .Where(token => token.Id == id)
            .Select(token => token.Surface)
            .SingleAsync();

    private static Task<SessionSurface> SurfaceOfChallengeAsync(AuthDbContext db, Guid id) =>
        db
            .MfaChallenges.IgnoreQueryFilters()
            .AsNoTracking()
            .Where(challenge => challenge.Id == id)
            .Select(challenge => challenge.Surface)
            .SingleAsync();

    private static AuthDbContext NewContext() =>
        new(
            new DbContextOptionsBuilder<AuthDbContext>().UseSqlServer(AuthIntegrationDatabase.ConnectionString).Options,
            new NoTenant()
        );

    private sealed class NoTenant : ITenantContext
    {
        public Guid TenantId => Guid.Empty;
        public bool HasTenant => false;

        public void SetTenant(Guid id) { }
    }
}
