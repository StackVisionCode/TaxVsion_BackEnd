using BuildingBlocks.Results;
using Microsoft.Extensions.Logging;
using TaxVision.Auth.Application.Common;
using TaxVision.Auth.Application.Users.Commands;
using TaxVision.Auth.Application.Users.Login;
using TaxVision.Auth.Domain.Audit;
using TaxVision.Auth.Domain.RefreshTokens;
using TaxVision.Auth.Domain.Users;

namespace TaxVision.Auth.Tests.Application;

/// <summary>
/// V2-F4-L02: el operador deja de entrar por el login del CRM (<c>POST /auth/login</c>). Tres modos por configuración:
/// <c>Allow</c> no cambia nada, <c>Observe</c> deja pasar y lo registra, <c>Reject</c> responde el error genérico.
/// </summary>
public sealed class WorkspaceLoginPlatformAdminTests
{
    [Fact]
    public async Task Reject_mode_returns_generic_error()
    {
        var world = new World(UserActorType.PlatformAdmin, WorkspaceLoginPlatformAdminMode.Reject);

        var result = await world.LoginAsync(SessionSurface.Workspace);

        Assert.Equal(LoginPasswordCheck.InvalidCredentials, result.Error);
        Assert.Empty(world.Account.Sessions.Sessions);
        var log = Assert.Single(world.Account.Audit.Logs);
        Assert.Equal(AuthAuditAction.LoginFailed, log.Action);
        Assert.Equal("""{"reason":"workspace_operator_rejected"}""", log.DetailsJson);
        Assert.False(world.User.HasLoginFailures);
    }

    // Mismo error que una contraseña mala: la respuesta no dice que la cuenta existe ni que es de plataforma.
    [Fact]
    public async Task Reject_mode_answers_the_same_with_a_wrong_password()
    {
        var world = new World(UserActorType.PlatformAdmin, WorkspaceLoginPlatformAdminMode.Reject);

        var right = await world.LoginAsync(SessionSurface.Workspace);
        var wrong = await world.LoginAsync(SessionSurface.Workspace, password: "wrong");

        Assert.Equal(right.Error, wrong.Error);
    }

    [Fact]
    public async Task Observe_mode_logs_and_allows()
    {
        var world = new World(UserActorType.PlatformAdmin, WorkspaceLoginPlatformAdminMode.Observe);

        var result = await world.LoginAsync(SessionSurface.Workspace);

        Assert.True(result.IsSuccess);
        Assert.NotNull(result.Value.Tokens);
        var entry = Assert.Single(world.Logger.Entries);
        Assert.Equal(LogLevel.Warning, entry.Level);
        Assert.Contains(world.User.Id.ToString(), entry.Message);
    }

    [Fact]
    public async Task Allow_mode_changes_nothing()
    {
        var world = new World(UserActorType.PlatformAdmin, WorkspaceLoginPlatformAdminMode.Allow);

        var result = await world.LoginAsync(SessionSurface.Workspace);

        Assert.True(result.IsSuccess);
        Assert.Empty(world.Logger.Entries);
    }

    [Fact]
    public async Task Reject_mode_does_not_touch_office_staff()
    {
        var world = new World(UserActorType.TenantAdmin, WorkspaceLoginPlatformAdminMode.Reject);

        var result = await world.LoginAsync(SessionSurface.Workspace);

        Assert.True(result.IsSuccess);
    }

    // La consola tiene su propio login (la app de soporte se retiró en V2-F9-L03).
    [Theory]
    [InlineData(SessionSurface.PlatformConsole)]
    public async Task Reject_mode_does_not_touch_the_operator_surfaces(SessionSurface surface)
    {
        var world = new World(UserActorType.PlatformAdmin, WorkspaceLoginPlatformAdminMode.Reject);

        var result = await world.LoginAsync(surface);

        Assert.True(result.IsSuccess);
    }

    [Fact]
    public void The_shipped_configuration_starts_in_reject()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "TaxVision.slnx")))
            dir = dir.Parent;
        Assert.NotNull(dir);
        using var json = System.Text.Json.JsonDocument.Parse(
            File.ReadAllText(Path.Combine(dir!.FullName, "src", "Services", "Auth", "Api", "appsettings.json"))
        );

        var mode = json.RootElement.GetProperty("Auth").GetProperty("WorkspaceLogin").GetProperty("PlatformAdminMode");

        Assert.Equal("Reject", mode.GetString());
    }

    private sealed class World(UserActorType actorType, WorkspaceLoginPlatformAdminMode mode)
    {
        public AccountSessionFixture Account { get; } = new(actorType);
        public User User => Account.Admin;
        public ListLogger<LoginDiscovery> Logger { get; } = new();

        public Task<Result<LoginResponse>> LoginAsync(SessionSurface surface, string password = "secret")
        {
            var mfa = new InMemoryMfaRepository();
            var steps = LoginStepsFixture.Build(
                Account,
                new NoUserLoginLock(),
                mfa,
                new NoopSessionTakeoverTicketStore(),
                new PermissiveLoginThrottler(),
                new MfaOptions { Enforced = false },
                workspaceLogin: new WorkspaceLoginOptions { PlatformAdminMode = mode },
                discoveryLogger: Logger
            );
            // El operador ya enrolado: así la consola llega a emitir y se mide solo la puerta del login.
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

internal sealed class ListLogger<T> : ILogger<T>
{
    public List<(LogLevel Level, string Message)> Entries { get; } = [];

    public IDisposable? BeginScope<TState>(TState state)
        where TState : notnull => null;

    public bool IsEnabled(LogLevel logLevel) => true;

    public void Log<TState>(
        LogLevel logLevel,
        EventId eventId,
        TState state,
        Exception? exception,
        Func<TState, Exception?, string> formatter
    ) => Entries.Add((logLevel, formatter(state, exception)));
}
