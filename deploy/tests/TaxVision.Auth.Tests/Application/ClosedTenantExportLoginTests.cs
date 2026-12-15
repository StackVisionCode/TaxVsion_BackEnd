using BuildingBlocks.Results;
using BuildingBlocks.Tenancy;
using Microsoft.Extensions.Options;
using TaxVision.Auth.Application.Abstractions;
using TaxVision.Auth.Application.CentralLogin.Commands;
using TaxVision.Auth.Application.Common;
using TaxVision.Auth.Application.Users.Commands;
using TaxVision.Auth.Domain.Audit;
using TaxVision.Auth.Domain.Mfa;
using TaxVision.Auth.Domain.RefreshTokens;
using TaxVision.Auth.Domain.Tenants;
using TaxVision.Auth.Domain.Users;
using TaxVision.Auth.Infrastructure.Security;

namespace TaxVision.Auth.Tests.Application;

/// <summary>
/// V2-F5-L12: durante la ventana de exportación de una oficina cerrada solo su TenantAdmin entra, y con la marca de
/// solo exportación. Los empleados siguen viendo la oficina inactiva y al vencer la ventana nadie renueva.
/// </summary>
public sealed class ClosedTenantExportLoginTests
{
    private const string Password = "export-pass";

    [Fact]
    public async Task Only_tenant_admin_gets_export_only_token()
    {
        var world = new World();

        var discovered = await world.DiscoverAsync(World.AdminEmail);
        Assert.True(discovered.IsSuccess);
        var session = await world.ExchangeAsync(discovered.Value.Ticket!.Value);

        Assert.True(session.IsSuccess);
        Assert.True(world.Jwt.ExportOnly.Last());
        var audit = Assert.Single(world.Audit.Logs, log => log.Action == AuthAuditAction.ClosedTenantExportLogin);
        Assert.Equal(world.Tenant.Id, audit.TenantId);
        Assert.Equal(world.Admin.Id, audit.UserId);
    }

    [Fact]
    public async Task An_admin_without_mfa_exports_even_if_the_office_requires_it_from_others()
    {
        var world = new World(mfaEnforced: true);
        var policy = TenantMfaPolicy.CreateDefault(world.Tenant.Id);
        policy.Update(requireForEmployees: true, requireForCustomerPortal: true, trustedDeviceDays: 30);
        world.Mfa.Policy = policy;

        var discovered = await world.DiscoverAsync(World.AdminEmail);
        Assert.True((await world.ExchangeAsync(discovered.Value.Ticket!.Value)).IsSuccess);

        Assert.False(world.Jwt.Issued[^1].MfaEnrollmentOnly);
        Assert.True(world.Jwt.ExportOnly[^1]);
    }

    [Fact]
    public async Task An_admin_who_must_change_the_password_changes_it_and_then_exports()
    {
        var world = new World();
        world.Admin.RequireChange();

        var discovered = await world.DiscoverAsync(World.AdminEmail);
        var session = await world.ExchangeAsync(discovered.Value.Ticket!.Value);
        Assert.True(world.Jwt.PasswordChangeOnly[^1]);
        Assert.False(world.Jwt.ExportOnly[^1]);

        world.Admin.ChangePassword("hashed:new-pass", DateTime.UtcNow);
        Assert.True((await world.RefreshAsync(session.Value.RefreshToken!)).IsSuccess);
        Assert.False(world.Jwt.PasswordChangeOnly[^1]);
        Assert.True(world.Jwt.ExportOnly[^1]);
    }

    [Fact]
    public async Task The_export_only_token_downloads_only_after_the_release()
    {
        var world = new World();
        var issued = await world.Issuer.StartSessionAsync(
            world.Admin,
            "UTC",
            [],
            ["pwd"],
            "Chrome",
            SessionSurface.Workspace
        );
        Assert.True(world.Jwt.ExportOnly.Last());
        Assert.False(world.Jwt.ExportReleased.Last());

        var now = DateTime.UtcNow;
        world.Tenant.ResolveExportRequest(now.AddDays(7), now.AddDays(-60), now);
        Assert.True((await world.RefreshAsync(issued.RefreshToken)).IsSuccess);
        Assert.True(world.Jwt.ExportOnly.Last());
        Assert.True(world.Jwt.ExportReleased.Last());
    }

    [Fact]
    public async Task While_the_request_waits_the_office_keeps_entering_after_its_window()
    {
        var world = new World();
        world.Tenant.MarkExportRequested(DateTime.UtcNow);
        world.Tenant.SetExportWindow(DateTime.UtcNow.AddMinutes(-1));

        var discovered = await world.DiscoverAsync(World.AdminEmail);

        Assert.True((await world.ExchangeAsync(discovered.Value.Ticket!.Value)).IsSuccess);
    }

    [Fact]
    public async Task Employees_still_get_tenant_inactive()
    {
        var world = new World();

        var discovered = await world.DiscoverAsync(World.EmployeeEmail);
        Assert.Equal("Auth.Invalid", discovered.Error.Code);

        // Un vale de empleado (emitido antes del cierre) tampoco se canjea.
        var ticket = await world.Tickets.IssueAsync(new HandoffTicketPayload(world.Tenant.Id, world.Employee.Id));
        Assert.Equal("Auth.HandoffInvalid", (await world.ExchangeAsync(ticket)).Error.Code);

        // Ni renueva una sesión que quedara viva.
        var issued = await world.Issuer.StartSessionAsync(
            world.Employee,
            "UTC",
            [],
            ["pwd"],
            "Chrome",
            SessionSurface.Workspace
        );
        Assert.Equal("Tenant.Inactive", (await world.RefreshAsync(issued.RefreshToken)).Error.Code);
    }

    [Fact]
    public async Task Refresh_after_window_fails()
    {
        var world = new World();
        var issued = await world.Issuer.StartSessionAsync(
            world.Admin,
            "UTC",
            [],
            ["pwd"],
            "Chrome",
            SessionSurface.Workspace
        );

        var inside = await world.RefreshAsync(issued.RefreshToken);
        Assert.True(inside.IsSuccess);
        Assert.True(world.Jwt.ExportOnly.Last());

        world.Tenant.SetExportWindow(DateTime.UtcNow.AddMinutes(-1));
        var after = await world.RefreshAsync(inside.Value.RefreshToken);

        Assert.Equal("Tenant.Inactive", after.Error.Code);
    }

    [Fact]
    public async Task With_the_flag_off_the_closed_office_stays_out()
    {
        var world = new World(enabled: false);

        Assert.Equal("Auth.Invalid", (await world.DiscoverAsync(World.AdminEmail)).Error.Code);
        var ticket = await world.Tickets.IssueAsync(new HandoffTicketPayload(world.Tenant.Id, world.Admin.Id));
        Assert.Equal("Auth.HandoffInvalid", (await world.ExchangeAsync(ticket)).Error.Code);
    }

    [Fact]
    public async Task An_active_office_gets_a_full_token()
    {
        var world = new World();
        world.Tenant.SetActive(true);
        world.Tenant.SetExportWindow(null);

        var discovered = await world.DiscoverAsync(World.AdminEmail);
        var session = await world.ExchangeAsync(discovered.Value.Ticket!.Value);

        Assert.True(session.IsSuccess);
        Assert.False(world.Jwt.ExportOnly.Last());
        Assert.DoesNotContain(world.Audit.Logs, log => log.Action == AuthAuditAction.ClosedTenantExportLogin);
    }

    private sealed class World
    {
        public const string AdminEmail = "admin@closed.test";
        public const string EmployeeEmail = "staff@closed.test";

        public Tenant Tenant { get; }
        public User Admin { get; }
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

        public World(bool enabled = true, bool mfaEnforced = false)
        {
            _mfaEnforced = mfaEnforced;
            Tenant = Tenant.Register(Guid.NewGuid(), "Closed", "closed", TenantKind.Customer, "Etc/UTC").Value;
            Tenant.SetActive(false);
            Tenant.SetExportWindow(DateTime.UtcNow.AddDays(30));
            Tenants.Add(Tenant);
            Admin = User.Register(
                Tenant.Id,
                "Ada",
                "Admin",
                AdminEmail,
                $"hashed:{Password}",
                UserActorType.TenantAdmin
            ).Value;
            Employee = User.Register(
                Tenant.Id,
                "Eve",
                "Staff",
                EmployeeEmail,
                $"hashed:{Password}",
                UserActorType.TenantEmployee
            ).Value;
            Users.Add(Admin);
            Users.Add(Employee);
            Window = new ClosedTenantExportWindow(Options.Create(new ClosedTenantExportOptions { Enabled = enabled }));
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

        public Task<Result<DiscoverLoginResponse>> DiscoverAsync(string email) =>
            DiscoverLoginHandler.Handle(
                new DiscoverLoginCommand(email, Password),
                Users,
                Tenants,
                new PrefixedPasswordHasher(),
                Mfa,
                Discovery,
                Tickets,
                TokenService,
                new PermissiveLoginThrottler(),
                Audit,
                new FakeRequestContext(),
                new FakeCorrelationContext(),
                new FakeUnitOfWork(),
                Options.Create(new MfaOptions { Enforced = _mfaEnforced }),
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
                Mfa,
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
