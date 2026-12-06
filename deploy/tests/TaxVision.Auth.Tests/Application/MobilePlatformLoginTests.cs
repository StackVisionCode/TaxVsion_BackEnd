using BuildingBlocks.Results;
using BuildingBlocks.Web.Results;
using TaxVision.Auth.Application.Common;
using TaxVision.Auth.Application.Users.Commands;
using TaxVision.Auth.Application.Users.Login;
using TaxVision.Auth.Domain.Audit;
using TaxVision.Auth.Domain.RefreshTokens;
using TaxVision.Auth.Domain.Users;

namespace TaxVision.Auth.Tests.Application;

/// <summary>
/// V2-F9-L03: la app móvil de soporte se retiró. El operador entra solo por la consola web; en
/// <c>POST /auth/mobile/support/login</c> recibe lo mismo que unas credenciales inválidas.
/// </summary>
public sealed class MobilePlatformLoginTests
{
    [Fact]
    public async Task Operator_gets_same_response_as_invalid_credentials()
    {
        var operatorWorld = new World(UserActorType.PlatformAdmin);
        var staffWorld = new World(UserActorType.TenantEmployee);

        var operatorLogin = await operatorWorld.LoginAsync(SessionSurface.SupportMobile, "secret");
        var badPassword = await staffWorld.LoginAsync(SessionSurface.Workspace, "wrong");

        Assert.True(operatorLogin.IsFailure);
        Assert.Equal(LoginPasswordCheck.InvalidCredentials, operatorLogin.Error);
        Assert.Equal(badPassword.Error, operatorLogin.Error);
        Assert.Equal(badPassword.Error.ToHttpStatusCode(), operatorLogin.Error.ToHttpStatusCode());
        Assert.Empty(operatorWorld.Account.Sessions.Sessions);
        Assert.False(operatorWorld.User.HasLoginFailures);
        var log = Assert.Single(operatorWorld.Account.Audit.Logs);
        Assert.Equal(AuthAuditAction.LoginFailed, log.Action);
        Assert.Equal("""{"reason":"surface_not_allowed"}""", log.DetailsJson);
    }

    // Contraseña buena o mala: la respuesta no dice que la cuenta existe ni que es de plataforma.
    [Fact]
    public async Task Operator_right_and_wrong_password_answer_the_same()
    {
        var world = new World(UserActorType.PlatformAdmin);

        var right = await world.LoginAsync(SessionSurface.SupportMobile, "secret");
        var wrong = await world.LoginAsync(SessionSurface.SupportMobile, "wrong");

        Assert.Equal(right.Error, wrong.Error);
    }

    [Fact]
    public async Task Console_login_still_opens_for_the_operator()
    {
        var world = new World(UserActorType.PlatformAdmin);

        var result = await world.LoginAsync(SessionSurface.PlatformConsole, "secret");

        Assert.True(result.IsSuccess);
    }

    [Fact]
    public void No_actor_opens_a_support_app_session()
    {
        foreach (var actor in Enum.GetValues<UserActorType>())
            Assert.False(MobileSurfacePolicy.Allows(new World(actor).User, SessionSurface.SupportMobile));
    }

    private sealed class World(UserActorType actorType)
    {
        public AccountSessionFixture Account { get; } = new(actorType);
        public User User => Account.Admin;

        public Task<Result<LoginResponse>> LoginAsync(SessionSurface surface, string password)
        {
            var mfa = new InMemoryMfaRepository();
            var steps = LoginStepsFixture.Build(
                Account,
                new NoUserLoginLock(),
                mfa,
                new NoopSessionTakeoverTicketStore(),
                new PermissiveLoginThrottler(),
                new MfaOptions { Enforced = false }
            );
            // Operador ya enrolado: la consola llega a emitir y se mide solo la puerta de la superficie.
            mfa.Enroll(User);
            return LoginHandler.Handle(
                new LoginCommand(Account.Tenant.Id, User.Email, password, Surface: surface),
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
