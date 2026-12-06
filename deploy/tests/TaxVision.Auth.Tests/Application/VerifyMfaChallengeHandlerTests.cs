using BuildingBlocks.Results;
using TaxVision.Auth.Application.Mfa.Commands;
using TaxVision.Auth.Application.Users.Commands;
using TaxVision.Auth.Domain.Mfa;
using TaxVision.Auth.Domain.RefreshTokens;
using TaxVision.Auth.Domain.Sessions;
using TaxVision.Auth.Domain.Users;

namespace TaxVision.Auth.Tests.Application;

/// <summary>
/// Paso 2 del login clásico. La superficie la fija el controller: la web abre sesiones web y la ruta de las apps
/// abre sesiones móviles, solo para quien la política permite (el staff de oficina nunca).
/// </summary>
public sealed class VerifyMfaChallengeHandlerTests
{
    private const string Ticket = "login-ticket";
    private const string Code = "123456";

    private static (AccountSessionFixture World, InMemoryMfaRepository Mfa) WithChallenge(
        UserActorType actorType,
        SessionSurface askedOn = SessionSurface.Workspace
    )
    {
        var world = new AccountSessionFixture(actorType);
        var mfa = new InMemoryMfaRepository();
        mfa.Challenges.Add(
            MfaChallenge.Create(
                world.Tenant.Id,
                world.Admin.Id,
                Guid.NewGuid(),
                world.TokenService.Hash(Ticket),
                world.TokenService.Hash(Code),
                TimeSpan.FromMinutes(5),
                askedOn
            )
        );
        return (world, mfa);
    }

    private static Task<Result<MfaVerifyResponse>> VerifyAsync(
        AccountSessionFixture world,
        InMemoryMfaRepository mfa,
        SessionSurface surface,
        string code = Code
    ) =>
        VerifyMfaChallengeHandler.Handle(
            new VerifyMfaChallengeCommand(Ticket, code, null, Surface: surface),
            mfa,
            world.TokenService,
            world.Users,
            world.Tenants,
            world.Roles,
            new NoTotp(),
            new NoProtector(),
            world.Issuer,
            world.Sessions,
            new NoopSessionTakeoverTicketStore(),
            new FakeSessionLifetimeGate(),
            world.Audit,
            world.Request,
            world.Correlation,
            world.UnitOfWork,
            ApplicationAccessTestKit.Gate(),
            CancellationToken.None
        );

    [Fact]
    public async Task A_secured_account_cannot_finish_the_mfa_step()
    {
        // La oficina aseguró la cuenta entre la contraseña y el código: el desafío pendiente ya no abre sesión.
        var (world, mfa) = WithChallenge(UserActorType.TenantAdmin);
        world.Admin.Secure();

        var result = await VerifyAsync(world, mfa, SessionSurface.Workspace);

        Assert.True(result.IsFailure);
        Assert.Empty(world.Sessions.Sessions);
    }

    [Fact]
    public async Task The_web_route_keeps_opening_web_sessions()
    {
        var (world, mfa) = WithChallenge(UserActorType.TenantAdmin);

        var result = await VerifyAsync(world, mfa, SessionSurface.Workspace);

        Assert.NotNull(result.Value.Tokens);
        Assert.Equal(SessionChannel.Web, Assert.Single(world.Sessions.Sessions).Channel);
    }

    // V2-F9-L03: la app de soporte se retiró; un desafío pendiente de ahí recibe el error genérico.
    [Fact]
    public async Task An_operator_completing_mfa_on_the_retired_support_app_gets_the_generic_error()
    {
        var (world, mfa) = WithChallenge(UserActorType.PlatformAdmin, askedOn: SessionSurface.SupportMobile);

        var result = await VerifyAsync(world, mfa, SessionSurface.SupportMobile);

        Assert.Equal("Auth.MfaInvalid", result.Error.Code);
        Assert.Empty(world.Sessions.Sessions);
    }

    // El desafío queda atado a la superficie que lo pidió, aunque la política deje a esa cuenta usar la otra.
    [Fact]
    public async Task A_challenge_asked_on_the_web_is_not_completed_on_the_app_route()
    {
        var (world, mfa) = WithChallenge(UserActorType.PlatformAdmin, askedOn: SessionSurface.Workspace);

        var result = await VerifyAsync(world, mfa, SessionSurface.SupportMobile);

        Assert.Equal("Auth.MfaInvalid", result.Error.Code);
        Assert.Empty(world.Sessions.Sessions);
        Assert.Null(mfa.Challenges[0].ConsumedAtUtc);
    }

    [Fact]
    public async Task A_challenge_asked_on_the_app_is_not_completed_on_the_web_route()
    {
        var (world, mfa) = WithChallenge(UserActorType.PlatformAdmin, askedOn: SessionSurface.SupportMobile);

        var result = await VerifyAsync(world, mfa, SessionSurface.Workspace);

        Assert.Equal("Auth.MfaInvalid", result.Error.Code);
        Assert.Empty(world.Sessions.Sessions);
        Assert.Null(mfa.Challenges[0].ConsumedAtUtc);
    }

    // La otra superficie no gasta los intentos ni el desafío: su dueño lo termina por donde lo pidió.
    [Fact]
    public async Task A_try_on_the_wrong_route_does_not_spend_the_challenge()
    {
        var (world, mfa) = WithChallenge(UserActorType.PlatformAdmin, askedOn: SessionSurface.PlatformConsole);

        await VerifyAsync(world, mfa, SessionSurface.Workspace);
        var result = await VerifyAsync(world, mfa, SessionSurface.PlatformConsole);

        Assert.Equal(0, mfa.Challenges[0].Attempts);
        Assert.NotNull(result.Value.Tokens);
        Assert.Equal(SessionSurface.PlatformConsole, Assert.Single(world.Sessions.Tokens).Surface);
    }

    // Un desafío del login web no se puede terminar por la ruta de las apps para llevarse una sesión sin binding.
    [Fact]
    public async Task Office_staff_completing_mfa_on_the_app_route_get_no_session()
    {
        var (world, mfa) = WithChallenge(UserActorType.TenantAdmin);

        var result = await VerifyAsync(world, mfa, SessionSurface.Mobile);

        Assert.Equal("Auth.MfaInvalid", result.Error.Code);
        Assert.Empty(world.Sessions.Sessions);
    }

    // Un código errado suma al bloqueo de la cuenta: un desafío nuevo no da intentos nuevos.
    [Fact]
    public async Task A_wrong_code_counts_toward_the_account_lockout()
    {
        var (world, mfa) = WithChallenge(UserActorType.PlatformAdmin);
        for (var i = 0; i < LockoutPolicy.MaxFailedAttempts - 1; i++)
            world.Admin.RegisterFailedLogin(
                DateTime.UtcNow,
                LockoutPolicy.MaxFailedAttempts,
                LockoutPolicy.LockoutDuration
            );

        var result = await VerifyAsync(world, mfa, SessionSurface.Workspace, "000000");

        Assert.True(result.IsFailure);
        Assert.True(world.Admin.IsLockedOut(DateTime.UtcNow));
    }

    [Fact]
    public async Task A_locked_account_cannot_finish_the_mfa_step_even_with_the_right_code()
    {
        var (world, mfa) = WithChallenge(UserActorType.PlatformAdmin);
        world.Admin.RegisterFailedLogin(DateTime.UtcNow, 1, LockoutPolicy.LockoutDuration);

        var result = await VerifyAsync(world, mfa, SessionSurface.Workspace);

        Assert.Equal("Auth.LockedOut", result.Error.Code);
        Assert.Empty(world.Sessions.Sessions);
    }

    [Fact]
    public async Task The_right_code_clears_the_login_failures()
    {
        var (world, mfa) = WithChallenge(UserActorType.TenantAdmin);
        world.Admin.RegisterFailedLogin(
            DateTime.UtcNow,
            LockoutPolicy.MaxFailedAttempts,
            LockoutPolicy.LockoutDuration
        );

        var result = await VerifyAsync(world, mfa, SessionSurface.Workspace);

        Assert.True(result.IsSuccess, result.IsFailure ? result.Error.Code : null);
        Assert.False(world.Admin.HasLoginFailures);
    }

    private sealed class NoTotp : TaxVision.Auth.Application.Abstractions.ITotpService
    {
        public long? MatchStep(string base32Secret, string code, DateTime utcNow) =>
            ValidateCode(base32Secret, code, utcNow) ? (long)(utcNow - DateTime.UnixEpoch).TotalSeconds / 30 : null;

        public string GenerateSecret() => throw new NotSupportedException();

        public string BuildOtpAuthUri(string accountName, string base32Secret, string issuer) =>
            throw new NotSupportedException();

        public bool ValidateCode(string base32Secret, string code, DateTime utcNow) =>
            throw new NotSupportedException();
    }

    private sealed class NoProtector : BuildingBlocks.Security.ISecretProtector
    {
        public string Protect(string plaintext) => throw new NotSupportedException();

        public bool TryUnprotect(
            string? protectedValue,
            out string plaintext,
            out BuildingBlocks.Security.SecretUnprotectFailure failure
        ) => throw new NotSupportedException();
    }
}
