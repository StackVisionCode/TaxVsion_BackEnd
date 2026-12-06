using Microsoft.Extensions.Options;
using TaxVision.Auth.Application.Common;
using TaxVision.Auth.Application.PlatformConsole;
using TaxVision.Auth.Domain.RefreshTokens;
using TaxVision.Auth.Domain.Users;
using TaxVision.Auth.Infrastructure.Security;

namespace TaxVision.Auth.Tests.Application;

/// <summary>
/// V2-F4-L01: al confirmar el autenticador, la consola recibe la sesión completa en la misma sesión. La cadena
/// restringida se revoca y la nueva sale por <see cref="RestrictedTokenMarks"/>.
/// </summary>
public sealed class CompletePlatformConsoleEnrollmentTests
{
    [Fact]
    public async Task An_enrolled_operator_gets_a_full_console_chain_in_the_same_session()
    {
        var world = new World();
        var (sessionId, restricted) = await world.StartConsoleSessionAsync();
        world.Mfa.Enroll(world.User);

        var result = await world.CompleteAsync(world.User.Id, sessionId);

        Assert.True(result.IsSuccess, result.IsFailure ? result.Error.Code : null);
        Assert.False(restricted.IsActive);
        var issued = world.Jwt.Issued[^1];
        Assert.Equal(SessionSurface.PlatformConsole, issued.Surface);
        Assert.Equal(sessionId, issued.SessionId);
        Assert.False(issued.MfaEnrollmentOnly);
        Assert.Equal(["pwd", "totp"], issued.AuthMethods);
        Assert.Equal(1, world.Account.UnitOfWork.SaveChangesCallCount);
    }

    [Fact]
    public async Task Without_a_confirmed_method_the_session_stays_restricted()
    {
        var world = new World();
        var (sessionId, restricted) = await world.StartConsoleSessionAsync();

        var result = await world.CompleteAsync(world.User.Id, sessionId);

        Assert.Equal("Auth.MfaEnrollmentRequired", result.Error.Code);
        Assert.True(restricted.IsActive);
    }

    [Fact]
    public async Task Another_users_session_is_refused()
    {
        var world = new World();
        var (sessionId, _) = await world.StartConsoleSessionAsync();
        world.Mfa.Enroll(world.User);

        var result = await world.CompleteAsync(Guid.NewGuid(), sessionId);

        Assert.Equal("Auth.InvalidSession", result.Error.Code);
    }

    // Solo una sesión de la consola: la del CRM no se convierte por esta puerta.
    [Fact]
    public async Task A_session_without_a_console_chain_is_refused()
    {
        var world = new World();
        var issued = await world.Issuer.StartSessionAsync(
            world.User,
            "UTC",
            [],
            ["pwd"],
            "Chrome",
            SessionSurface.Workspace
        );
        world.Mfa.Enroll(world.User);

        var result = await world.CompleteAsync(world.User.Id, issued.SessionId);

        Assert.Equal("Auth.InvalidSession", result.Error.Code);
    }

    private sealed class World
    {
        public World()
        {
            Issuer = new AuthSessionIssuer(
                Account.Sessions,
                Account.TokenService,
                Jwt,
                Account.Request,
                Options.Create(new RefreshTokenOptions()),
                Mfa,
                Options.Create(new MfaOptions { Enforced = false }),
                new NoSessionLocationResolver(),
                new FixedOperatorAttestation()
            );
        }

        public AccountSessionFixture Account { get; } = new(UserActorType.PlatformAdmin);
        public User User => Account.Admin;
        public InMemoryMfaRepository Mfa { get; } = new();
        public CapturingJwtTokenGenerator Jwt { get; } = new();
        public AuthSessionIssuer Issuer { get; }

        public async Task<(Guid SessionId, RefreshToken Restricted)> StartConsoleSessionAsync()
        {
            var issued = await Issuer.StartSessionAsync(
                User,
                "UTC",
                [],
                ["pwd"],
                "Chrome",
                SessionSurface.PlatformConsole
            );
            Assert.True(Jwt.Issued[^1].MfaEnrollmentOnly);
            return (issued.SessionId, Account.Sessions.Tokens.Single(token => token.SessionId == issued.SessionId));
        }

        public Task<BuildingBlocks.Results.Result<TaxVision.Auth.Application.Users.Commands.AuthTokensResponse>> CompleteAsync(
            Guid userId,
            Guid sessionId
        ) =>
            CompletePlatformConsoleEnrollmentHandler.Handle(
                new CompletePlatformConsoleEnrollmentCommand(userId, sessionId),
                Account.Sessions,
                Account.Users,
                Account.Tenants,
                Account.Roles,
                Mfa,
                Issuer,
                Account.UnitOfWork,
                CancellationToken.None
            );
    }
}
