using System.Security.Claims;
using BuildingBlocks.ActorTypeAuthorization;
using BuildingBlocks.Results;
using BuildingBlocks.Tenancy;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using TaxVision.Auth.Api.Controllers;
using TaxVision.Auth.Application.Common;
using TaxVision.Auth.Application.Mfa.Commands;
using TaxVision.Auth.Application.PlatformConsole;
using TaxVision.Auth.Application.Sessions.Commands;
using TaxVision.Auth.Application.Users.Commands;
using TaxVision.Auth.Application.Users.Login;
using TaxVision.Auth.Domain.Audit;
using TaxVision.Auth.Domain.Mfa;
using TaxVision.Auth.Domain.RefreshTokens;
using TaxVision.Auth.Domain.Users;
using TaxVision.Auth.Tests.Application;

namespace TaxVision.Auth.Tests.Api;

/// <summary>
/// V2-F4-L01: login de la consola de plataforma. Solo el operador, siempre con MFA, con superficie y cadena propias.
/// El login real (sus cuatro pasos) corre detrás del bus para probar la respuesta que ve la consola.
/// </summary>
public sealed class PlatformConsoleAuthControllerTests
{
    [Fact]
    public async Task Login_uses_the_console_surface_and_the_platform_tenant()
    {
        var bus = new FakeMessageBus
        {
            InvokeHandler = _ => Result.Failure<LoginResponse>(LoginPasswordCheck.InvalidCredentials),
        };

        await new PlatformConsoleAuthController(bus).Login(
            new PlatformConsoleAuthController.ConsoleLoginRequest("ops@example.com", "secret"),
            CancellationToken.None
        );

        var command = Assert.IsType<LoginCommand>(Assert.Single(bus.Invoked));
        Assert.Equal(PlatformTenant.Id, command.TenantId);
        Assert.Equal(SessionSurface.PlatformConsole, command.Surface);
        Assert.Equal(UserAccountKind.Staff, command.AccountKind);
    }

    // Nunca revelar si la cuenta existe: un usuario de oficina recibe lo mismo que un email desconocido.
    [Fact]
    public async Task Office_user_gets_generic_error()
    {
        var office = new ConsoleWorld(UserActorType.TenantAdmin);
        var unknown = new ConsoleWorld(UserActorType.TenantAdmin);

        var officeAnswer = Assert.IsType<ObjectResult>(await office.LoginAsync(office.User.Email));
        var unknownAnswer = Assert.IsType<ObjectResult>(await unknown.LoginAsync("nobody@example.com"));

        Assert.Equal(StatusCodes.Status401Unauthorized, officeAnswer.StatusCode);
        Assert.Equal(unknownAnswer.StatusCode, officeAnswer.StatusCode);
        Assert.Equal(LoginPasswordCheck.InvalidCredentials, officeAnswer.Value);
        Assert.Equal(unknownAnswer.Value, officeAnswer.Value);
        Assert.Empty(office.Account.Sessions.Sessions);
    }

    // La superficie es de plataforma aunque llegue la oficina correcta: misma respuesta, el motivo solo en auditoría.
    [Fact]
    public async Task Office_user_on_the_console_surface_is_refused_even_in_its_own_office()
    {
        var world = new ConsoleWorld(UserActorType.TenantAdmin);

        var result = await world.HandleLoginAsync(
            new LoginCommand(
                world.Account.Tenant.Id,
                world.User.Email,
                "secret",
                Surface: SessionSurface.PlatformConsole
            )
        );

        Assert.Equal(LoginPasswordCheck.InvalidCredentials, result.Error);
        Assert.Empty(world.Account.Sessions.Sessions);
        var log = Assert.Single(world.Account.Audit.Logs);
        Assert.Equal(AuthAuditAction.LoginFailed, log.Action);
        Assert.Equal("""{"reason":"surface_not_allowed"}""", log.DetailsJson);
    }

    // MFA obligatoria: aunque el interruptor de desarrollo la apague, la consola entrega solo el token de enrolamiento.
    [Fact]
    public async Task Operator_without_mfa_gets_enrollment_token()
    {
        var world = new ConsoleWorld(UserActorType.PlatformAdmin, mfaEnforced: false);

        var answer = Assert.IsType<OkObjectResult>(await world.LoginAsync(world.User.Email));

        var response = Assert.IsType<PlatformConsoleAuthController.ConsoleLoginResponse>(answer.Value);
        Assert.True(response.MfaSetupRequired);
        Assert.False(response.MfaRequired);
        Assert.Null(response.Tokens);
        var issued = Assert.Single(world.Account.Jwt.Issued);
        Assert.True(issued.MfaEnrollmentOnly);
        Assert.Equal(SessionSurface.PlatformConsole, issued.Surface);
        Assert.Equal($"access-{SessionSurface.PlatformConsole}-1", response.EnrollmentToken);
        Assert.Equal(SessionSurface.PlatformConsole, Assert.Single(world.Account.Sessions.Tokens).Surface);
    }

    [Fact]
    public async Task Operator_with_mfa_gets_a_console_challenge()
    {
        var world = new ConsoleWorld(UserActorType.PlatformAdmin, mfaEnforced: false);
        world.Mfa.Enroll(world.User);

        var answer = Assert.IsType<OkObjectResult>(await world.LoginAsync(world.User.Email));

        var response = Assert.IsType<PlatformConsoleAuthController.ConsoleLoginResponse>(answer.Value);
        Assert.True(response.MfaRequired);
        Assert.NotNull(response.LoginTicket);
        Assert.Null(response.Tokens);
        Assert.Null(response.EnrollmentToken);
        Assert.Equal(SessionSurface.PlatformConsole, Assert.Single(world.Mfa.Challenges).Surface);
        Assert.Empty(world.Account.Sessions.Sessions);
    }

    // SEC-R1: la consola pinta los días de la política, con el tope de una semana de los operadores.
    [Theory]
    [InlineData(null, 7)]
    [InlineData(3, 3)]
    [InlineData(30, 7)]
    public async Task Mfa_challenge_offers_the_trusted_device_days_capped_at_a_week(int? policyDays, int expected)
    {
        var world = new ConsoleWorld(UserActorType.PlatformAdmin, mfaEnforced: false);
        world.Mfa.Enroll(world.User);
        if (policyDays is { } days)
        {
            var policy = TenantMfaPolicy.CreateDefault(PlatformTenant.Id);
            policy.Update(policy.RequireForEmployees, policy.RequireForCustomerPortal, days);
            world.Mfa.Policy = policy;
        }

        var answer = Assert.IsType<OkObjectResult>(await world.LoginAsync(world.User.Email));

        var response = Assert.IsType<PlatformConsoleAuthController.ConsoleLoginResponse>(answer.Value);
        Assert.Equal(expected, response.TrustedDeviceDays);
    }

    // El token del dispositivo recordado viaja como el refresh: en una cookie HttpOnly, nunca en el cuerpo.
    [Fact]
    public async Task Remembered_device_goes_out_in_an_http_only_cookie_and_not_in_the_body()
    {
        var bus = new FakeMessageBus
        {
            InvokeHandler = _ =>
                Result.Success(MfaVerifyResponse.ForTokens(new AuthTokensResponse("a", "r", 900, "device-1"))),
        };
        var controller = WithHttpContext(new PlatformConsoleAuthController(bus));

        var result = await controller.VerifyMfa(
            new PlatformConsoleAuthController.ConsoleMfaVerifyRequest("ticket", "123456", RememberDevice: true),
            CancellationToken.None
        );

        var body = Assert.IsType<MfaVerifyResponse>(Assert.IsType<OkObjectResult>(result).Value);
        Assert.Null(body.Tokens!.DeviceToken);
        var cookies = controller.Response.Headers.SetCookie.ToString();
        Assert.Contains($"{PlatformConsoleAuthController.DeviceCookie}=device-1", cookies);
        Assert.Contains("max-age=604800", cookies, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task Login_reads_the_remembered_device_from_its_cookie()
    {
        var bus = new FakeMessageBus
        {
            InvokeHandler = _ => Result.Failure<LoginResponse>(LoginPasswordCheck.InvalidCredentials),
        };
        var controller = WithHttpContext(new PlatformConsoleAuthController(bus));
        controller.Request.Headers.Cookie = $"{PlatformConsoleAuthController.DeviceCookie}=device-1";

        await controller.Login(
            new PlatformConsoleAuthController.ConsoleLoginRequest("ops@example.com", "secret"),
            CancellationToken.None
        );

        Assert.Equal("device-1", Assert.IsType<LoginCommand>(Assert.Single(bus.Invoked)).DeviceToken);
    }

    [Fact]
    public async Task Refresh_is_bound_to_console_surface()
    {
        var bus = new FakeMessageBus { InvokeHandler = _ => Result.Success(new AuthTokensResponse("a", "r", 900)) };

        await new PlatformConsoleAuthController(bus).Refresh(
            new PlatformConsoleAuthController.ConsoleRefreshRequest("refresh-token"),
            CancellationToken.None
        );

        var command = Assert.IsType<RefreshAccessTokenCommand>(Assert.Single(bus.Invoked));
        Assert.Equal(SessionSurface.PlatformConsole, command.Surface);
        Assert.Null(command.ResolvedTenantId);
        Assert.Equal("refresh-token", command.RefreshToken);
    }

    // El refresh viaja en una cookie HttpOnly: un script de la página no lo puede leer.
    [Fact]
    public async Task Tokens_go_out_with_the_refresh_in_an_http_only_cookie_and_not_in_the_body()
    {
        var bus = new FakeMessageBus
        {
            InvokeHandler = _ => Result.Success(MfaVerifyResponse.ForTokens(new AuthTokensResponse("a", "r", 900))),
        };
        var controller = WithHttpContext(new PlatformConsoleAuthController(bus));

        var result = await controller.VerifyMfa(
            new PlatformConsoleAuthController.ConsoleMfaVerifyRequest("ticket", "123456"),
            CancellationToken.None
        );

        var body = Assert.IsType<MfaVerifyResponse>(Assert.IsType<OkObjectResult>(result).Value);
        Assert.Equal(string.Empty, body.Tokens!.RefreshToken);
        var cookie = controller.Response.Headers.SetCookie.ToString();
        Assert.Contains($"{PlatformConsoleAuthController.RefreshCookie}=r", cookie);
        Assert.Contains("httponly", cookie, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("secure", cookie, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("samesite=strict", cookie, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task Refresh_reads_the_cookie_before_the_body()
    {
        var bus = new FakeMessageBus { InvokeHandler = _ => Result.Success(new AuthTokensResponse("a", "r2", 900)) };
        var controller = WithHttpContext(new PlatformConsoleAuthController(bus));
        controller.Request.Headers.Cookie = $"{PlatformConsoleAuthController.RefreshCookie}=from-cookie";

        await controller.Refresh(null, CancellationToken.None);

        Assert.Equal("from-cookie", Assert.IsType<RefreshAccessTokenCommand>(Assert.Single(bus.Invoked)).RefreshToken);
    }

    [Fact]
    public async Task Refresh_without_cookie_or_body_is_refused_without_calling_auth()
    {
        var bus = new FakeMessageBus();
        var controller = WithHttpContext(new PlatformConsoleAuthController(bus));

        var result = await controller.Refresh(null, CancellationToken.None);

        Assert.Equal(StatusCodes.Status401Unauthorized, Assert.IsType<ObjectResult>(result).StatusCode);
        Assert.Empty(bus.Invoked);
    }

    private static PlatformConsoleAuthController WithHttpContext(PlatformConsoleAuthController controller)
    {
        controller.ControllerContext = new ControllerContext { HttpContext = new DefaultHttpContext() };
        return controller;
    }

    [Fact]
    public async Task Mfa_verify_only_completes_a_console_challenge()
    {
        var bus = new FakeMessageBus
        {
            InvokeHandler = _ => Result.Success(MfaVerifyResponse.ForTokens(new AuthTokensResponse("a", "r", 900))),
        };

        await new PlatformConsoleAuthController(bus).VerifyMfa(
            new PlatformConsoleAuthController.ConsoleMfaVerifyRequest("ticket", "123456"),
            CancellationToken.None
        );

        var command = Assert.IsType<VerifyMfaChallengeCommand>(Assert.Single(bus.Invoked));
        Assert.Equal(SessionSurface.PlatformConsole, command.Surface);
    }

    [Fact]
    public async Task Takeover_only_redeems_a_console_ticket()
    {
        var bus = new FakeMessageBus
        {
            InvokeHandler = _ => Result.Success(LoginResponse.ForTokens(new AuthTokensResponse("a", "r", 900))),
        };

        await new PlatformConsoleAuthController(bus).Takeover(
            new PlatformConsoleAuthController.ConsoleTakeoverRequest(Guid.NewGuid()),
            CancellationToken.None
        );

        Assert.Equal(
            SessionSurface.PlatformConsole,
            Assert.IsType<TakeoverSessionCommand>(Assert.Single(bus.Invoked)).Surface
        );
    }

    [Fact]
    public async Task Enroll_without_a_code_starts_the_authenticator_setup()
    {
        var bus = new FakeMessageBus
        {
            InvokeHandler = _ => Result.Success(new SetupTotpResponse("SECRET", "otpauth://totp/x")),
        };
        var controller = WithUser(new PlatformConsoleAuthController(bus), enrollmentPending: true);

        var answer = Assert.IsType<OkObjectResult>(
            await controller.EnrollMfa(new PlatformConsoleAuthController.ConsoleMfaEnrollRequest(null), default)
        );

        Assert.IsType<SetupTotpCommand>(Assert.Single(bus.Invoked));
        var response = Assert.IsType<PlatformConsoleAuthController.ConsoleMfaEnrollResponse>(answer.Value);
        Assert.Equal("SECRET", response.Secret);
        Assert.Equal("otpauth://totp/x", response.OtpAuthUri);
        Assert.Null(response.Tokens);
    }

    [Fact]
    public async Task Enroll_with_a_code_confirms_and_returns_console_tokens()
    {
        var bus = new FakeMessageBus
        {
            InvokeHandler = message =>
                message switch
                {
                    ConfirmTotpCommand => Result.Success(new ConfirmTotpResponse(["code-1"])),
                    CompletePlatformConsoleEnrollmentCommand => Result.Success(
                        new AuthTokensResponse("access", "refresh", 900)
                    ),
                    _ => throw new InvalidOperationException(message.GetType().Name),
                },
        };
        var controller = WithUser(new PlatformConsoleAuthController(bus), enrollmentPending: true);

        var answer = Assert.IsType<OkObjectResult>(
            await controller.EnrollMfa(new PlatformConsoleAuthController.ConsoleMfaEnrollRequest("123456"), default)
        );

        var complete = Assert.IsType<CompletePlatformConsoleEnrollmentCommand>(bus.Invoked[1]);
        Assert.Equal(SessionId, complete.SessionId);
        Assert.Equal(UserId, complete.UserId);
        var response = Assert.IsType<PlatformConsoleAuthController.ConsoleMfaEnrollResponse>(answer.Value);
        Assert.Equal("access", response.Tokens!.AccessToken);
        Assert.Equal(["code-1"], response.RecoveryCodes!);
    }

    // Una sesión completa no vuelve a enrolar por esta puerta.
    [Fact]
    public async Task Enroll_requires_an_enrollment_token_of_the_console()
    {
        var bus = new FakeMessageBus();
        var full = WithUser(new PlatformConsoleAuthController(bus), enrollmentPending: false);
        var crm = WithUser(
            new PlatformConsoleAuthController(bus),
            enrollmentPending: true,
            sessionSurface: SessionSurfaceClaim.Workspace
        );

        var fullAnswer = Assert.IsType<ObjectResult>(
            await full.EnrollMfa(new PlatformConsoleAuthController.ConsoleMfaEnrollRequest(null), default)
        );
        var crmAnswer = Assert.IsType<ObjectResult>(
            await crm.EnrollMfa(new PlatformConsoleAuthController.ConsoleMfaEnrollRequest(null), default)
        );

        Assert.Equal(StatusCodes.Status403Forbidden, fullAnswer.StatusCode);
        Assert.Equal(StatusCodes.Status403Forbidden, crmAnswer.StatusCode);
        Assert.Empty(bus.Invoked);
    }

    [Fact]
    public async Task Logout_ends_the_current_session()
    {
        var bus = new FakeMessageBus { InvokeHandler = _ => Result.Success() };
        var controller = WithUser(new PlatformConsoleAuthController(bus), enrollmentPending: false);

        Assert.IsType<NoContentResult>(await controller.Logout(CancellationToken.None));

        var command = Assert.IsType<LogoutCommand>(Assert.Single(bus.Invoked));
        Assert.Equal(UserId, command.UserId);
        Assert.Equal(SessionId, command.SessionId);
    }

    private static readonly Guid UserId = Guid.NewGuid();
    private static readonly Guid SessionId = Guid.NewGuid();

    private static PlatformConsoleAuthController WithUser(
        PlatformConsoleAuthController controller,
        bool enrollmentPending,
        string sessionSurface = SessionSurfaceClaim.PlatformConsole
    )
    {
        var claims = new List<Claim>
        {
            new("sub", UserId.ToString()),
            new("sid", SessionId.ToString()),
            new(ClaimNames.ActorType, "PlatformAdmin"),
            new(SessionSurfaceClaim.Type, sessionSurface),
        };
        if (enrollmentPending)
            claims.Add(new Claim(MfaEnrollmentToken.ClaimType, MfaEnrollmentToken.Pending));
        controller.ControllerContext = new ControllerContext
        {
            HttpContext = new DefaultHttpContext { User = new ClaimsPrincipal(new ClaimsIdentity(claims, "Bearer")) },
        };
        return controller;
    }

    /// <summary>El login real sobre dobles, detrás del bus del controlador.</summary>
    private sealed class ConsoleWorld
    {
        private readonly bool _mfaEnforced;

        public ConsoleWorld(UserActorType actorType, bool mfaEnforced = true)
        {
            _mfaEnforced = mfaEnforced;
            Account = new AccountSessionFixture(actorType);
        }

        public AccountSessionFixture Account { get; }
        public User User => Account.Admin;
        public InMemoryMfaRepository Mfa { get; } = new();

        public Task<IActionResult> LoginAsync(string email)
        {
            var bus = new FakeMessageBus
            {
                InvokeHandler = message => HandleLoginAsync((LoginCommand)message).GetAwaiter().GetResult(),
            };
            return new PlatformConsoleAuthController(bus, mfaPolicies: Mfa).Login(
                new PlatformConsoleAuthController.ConsoleLoginRequest(email, "secret"),
                CancellationToken.None
            );
        }

        public Task<Result<LoginResponse>> HandleLoginAsync(LoginCommand command)
        {
            var steps = LoginStepsFixture.Build(
                Account,
                new NoUserLoginLock(),
                Mfa,
                new NoopSessionTakeoverTicketStore(),
                new PermissiveLoginThrottler(),
                new MfaOptions { Enforced = _mfaEnforced }
            );
            return LoginHandler.Handle(
                command,
                steps.Discovery,
                steps.Password,
                steps.Mfa,
                steps.Session,
                Account.UnitOfWork,
                new FakeMessageBus(),
                CancellationToken.None
            );
        }
    }
}
