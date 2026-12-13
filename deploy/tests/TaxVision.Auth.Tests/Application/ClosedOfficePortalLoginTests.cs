using BuildingBlocks.Results;
using BuildingBlocks.Tenancy;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using TaxVision.Auth.Application.Abstractions;
using TaxVision.Auth.Application.CentralLogin.Commands;
using TaxVision.Auth.Application.Common;
using TaxVision.Auth.Application.Users.Commands;
using TaxVision.Auth.Application.Users.Login;
using TaxVision.Auth.Domain.Mfa;
using TaxVision.Auth.Domain.RefreshTokens;
using TaxVision.Auth.Domain.Tenants;
using TaxVision.Auth.Domain.Users;
using TaxVision.Auth.Infrastructure.Security;

namespace TaxVision.Auth.Tests.Application;

/// <summary>
/// CP-09 (D-91): durante el plazo de descarga de una oficina cerrada su cliente del portal entra, con el token
/// acotado (el emisor lo marca de solo descarga). Al vencer el plazo nadie del portal entra ni renueva; los empleados
/// siguen fuera.
/// </summary>
public sealed class ClosedOfficePortalLoginTests
{
    private const string Password = "portal-pass";

    [Fact]
    public async Task The_client_signs_in_on_the_portal_with_a_restricted_token()
    {
        var world = new World();

        var result = await world.LoginAsync(World.ClientEmail);

        Assert.True(result.IsSuccess, result.IsFailure ? result.Error.Code : null);
        Assert.NotNull(result.Value.Tokens);
        Assert.True(world.Jwt.ExportOnly.Last());
    }

    [Fact]
    public async Task The_client_signs_in_through_the_central_login()
    {
        var world = new World();

        var discovered = await world.DiscoverAsync(World.ClientEmail);
        Assert.True(discovered.IsSuccess, discovered.IsFailure ? discovered.Error.Code : null);
        var session = await world.ExchangeAsync(discovered.Value.Ticket!.Value);

        Assert.True(session.IsSuccess, session.IsFailure ? session.Error.Code : null);
        Assert.True(world.Jwt.ExportOnly.Last());
    }

    [Fact]
    public async Task A_billing_block_does_not_stop_the_download_window()
    {
        var world = new World();
        world.Tenant.SetBillingAccess(true, "Expired");

        var result = await world.LoginAsync(World.ClientEmail);

        Assert.True(result.IsSuccess, result.IsFailure ? result.Error.Code : null);
    }

    [Fact]
    public async Task After_the_window_the_client_is_out()
    {
        var world = new World();
        var issued = await world.Issuer.StartSessionAsync(
            world.Client,
            "UTC",
            [],
            ["pwd"],
            "Chrome",
            SessionSurface.Workspace
        );
        var inside = await world.RefreshAsync(issued.RefreshToken);
        Assert.True(inside.IsSuccess, inside.IsFailure ? inside.Error.Code : null);

        world.Tenant.SetPortalDownloadWindow(DateTime.UtcNow.AddMinutes(-1));

        Assert.Equal("Tenant.Inactive", (await world.RefreshAsync(inside.Value.RefreshToken)).Error.Code);
        Assert.Equal("Auth.Invalid", (await world.LoginAsync(World.ClientEmail)).Error.Code);
    }

    // El paso pendiente no se salta: primero se completa y la renovación ya sale de solo descarga.
    [Fact]
    public async Task A_client_who_must_set_up_mfa_completes_it_and_then_downloads()
    {
        var world = new World(mfaEnforced: true);
        var policy = TenantMfaPolicy.CreateDefault(world.Tenant.Id);
        policy.Update(requireForEmployees: true, requireForCustomerPortal: true, trustedDeviceDays: 30);
        world.Mfa.Policy = policy;

        var login = await world.LoginAsync(World.ClientEmail);
        Assert.True(world.Jwt.Issued[^1].MfaEnrollmentOnly);
        Assert.False(world.Jwt.ExportOnly[^1]);

        world.Mfa.Enroll(world.Client);
        Assert.True((await world.RefreshAsync(login.Value.Tokens!.RefreshToken)).IsSuccess);
        Assert.False(world.Jwt.Issued[^1].MfaEnrollmentOnly);
        Assert.True(world.Jwt.ExportOnly[^1]);
    }

    [Fact]
    public async Task A_client_who_must_change_the_password_changes_it_and_then_downloads()
    {
        var world = new World();
        world.Client.RequireChange();

        var login = await world.LoginAsync(World.ClientEmail);
        Assert.True(world.Jwt.PasswordChangeOnly[^1]);
        Assert.False(world.Jwt.ExportOnly[^1]);

        world.Client.ChangePassword("hashed:new-pass", DateTime.UtcNow);
        Assert.True((await world.RefreshAsync(login.Value.Tokens!.RefreshToken)).IsSuccess);
        Assert.False(world.Jwt.PasswordChangeOnly[^1]);
        Assert.True(world.Jwt.ExportOnly[^1]);
    }

    [Fact]
    public async Task Employees_stay_out()
    {
        var world = new World();

        Assert.Equal("Auth.Invalid", (await world.LoginAsync(World.EmployeeEmail)).Error.Code);
    }

    [Fact]
    public async Task The_mobile_app_stays_out()
    {
        var world = new World();

        Assert.False(world.Window.Admits(world.Tenant, world.Client, SessionSurface.Mobile));
        Assert.True(world.Window.Admits(world.Tenant, world.Client, SessionSurface.Workspace));
    }

    private sealed class World
    {
        public const string ClientEmail = "client@closed.test";
        public const string EmployeeEmail = "staff@closed.test";

        public Tenant Tenant { get; }
        public User Client { get; }
        public User Employee { get; }
        public InMemoryTenantRegistry Tenants { get; } = new();
        public InMemoryUserRepository Users { get; } = new();
        public InMemorySessionRepository Sessions { get; } = new();
        public InMemoryHandoffTicketStore Tickets { get; } = new();
        public InMemoryDiscoverySessionStore Discovery { get; } = new();
        public CapturingJwtTokenGenerator Jwt { get; } = new();
        public PredictableTokenService TokenService { get; } = new();
        public FakeAuthAuditWriter Audit { get; } = new();
        public ClosedTenantExportWindow Window { get; }
        public IAuthSessionIssuer Issuer { get; }
        public ApplicationAccessGate Access { get; }

        public InMemoryMfaRepository Mfa { get; } = new();
        private readonly bool _mfaEnforced;

        public World(bool mfaEnforced = false)
        {
            _mfaEnforced = mfaEnforced;
            Tenant = Tenant.Register(Guid.NewGuid(), "Closed", "closed", TenantKind.Customer, "Etc/UTC").Value;
            Tenant.SetActive(false);
            // Sin ventana de exportación del TenantAdmin: solo el plazo del portal.
            Tenant.SetPortalDownloadWindow(DateTime.UtcNow.AddDays(20));
            Tenants.Add(Tenant);
            Client = User.Register(
                Tenant.Id,
                "Cleo",
                "Client",
                ClientEmail,
                $"hashed:{Password}",
                UserActorType.CustomerPortal,
                Guid.NewGuid()
            ).Value;
            Employee = User.Register(
                Tenant.Id,
                "Eve",
                "Staff",
                EmployeeEmail,
                $"hashed:{Password}",
                UserActorType.TenantEmployee
            ).Value;
            Users.Add(Client);
            Users.Add(Employee);
            Window = new ClosedTenantExportWindow(Options.Create(new ClosedTenantExportOptions { Enabled = true }));
            Issuer = new AuthSessionIssuer(
                Sessions,
                TokenService,
                Jwt,
                new FakeRequestContext(),
                Options.Create(new RefreshTokenOptions()),
                Mfa,
                Options.Create(new MfaOptions { Enforced = mfaEnforced }),
                new NoSessionLocationResolver(),
                new FixedOperatorAttestation(),
                Tenants,
                Window
            );
            Access = ApplicationAccessTestKit.Gate(exportWindow: Window);
        }

        public Task<Result<LoginResponse>> LoginAsync(string email)
        {
            var trail = new AuthAuditTrail(Audit, new FakeRequestContext(), new FakeCorrelationContext());
            var session = new LoginSessionStep(
                new NoRolesRepository(),
                Issuer,
                Sessions,
                new NoopSessionTakeoverTicketStore(),
                new FakeSessionLifetimeGate(),
                trail
            );
            return LoginHandler.Handle(
                new LoginCommand(Tenant.Id, email, Password, AccountKind: null),
                new LoginDiscovery(
                    new PermissiveLoginThrottler(),
                    Tenants,
                    Users,
                    trail,
                    Options.Create(new WorkspaceLoginOptions()),
                    NullLogger<LoginDiscovery>.Instance,
                    new PrefixedPasswordHasher(),
                    Window
                ),
                new LoginPasswordCheck(
                    new PrefixedPasswordHasher(),
                    new NoUserLoginLock(),
                    new PermissiveLoginThrottler(),
                    trail,
                    Access
                ),
                new LoginMfaStep(
                    Mfa,
                    TokenService,
                    session,
                    trail,
                    Options.Create(new MfaOptions { Enforced = _mfaEnforced })
                ),
                session,
                new FakeUnitOfWork(),
                new FakeMessageBus(),
                CancellationToken.None
            );
        }

        public Task<Result<DiscoverLoginResponse>> DiscoverAsync(string email) =>
            DiscoverLoginHandler.Handle(
                new DiscoverLoginCommand(email, Password),
                Users,
                Tenants,
                new PrefixedPasswordHasher(),
                new NoMfaRepository(),
                Discovery,
                Tickets,
                TokenService,
                new PermissiveLoginThrottler(),
                Audit,
                new FakeRequestContext(),
                new FakeCorrelationContext(),
                new FakeUnitOfWork(),
                Options.Create(new MfaOptions { Enforced = false }),
                Access,
                CancellationToken.None
            );

        public Task<Result<HandoffSessionResponse>> ExchangeAsync(Guid ticket) =>
            ExchangeHandoffTicketHandler.Handle(
                new ExchangeHandoffTicketCommand(ticket),
                Tickets,
                Users,
                Tenants,
                new NoRolesRepository(),
                Issuer,
                Sessions,
                new NoopSessionTakeoverTicketStore(),
                new FakeSessionLifetimeGate(),
                new NoMfaRepository(),
                TokenService,
                Audit,
                new FakeRequestContext(),
                new FakeCorrelationContext(),
                new FakeUnitOfWork(),
                Access,
                CancellationToken.None
            );

        public Task<Result<AuthTokensResponse>> RefreshAsync(string refreshToken) =>
            RefreshAccessTokenHandler.Handle(
                new RefreshAccessTokenCommand(refreshToken, ResolvedTenantId: null),
                Sessions,
                TokenService,
                Users,
                Tenants,
                new NoRolesRepository(),
                Issuer,
                new FakeSessionLifetimeGate(),
                new RecordingAccessTokenDenylist(),
                Audit,
                new FakeRequestContext(),
                new FakeCorrelationContext(),
                new FakeUnitOfWork(),
                new FakeMessageBus(),
                Access,
                CancellationToken.None
            );
    }
}
