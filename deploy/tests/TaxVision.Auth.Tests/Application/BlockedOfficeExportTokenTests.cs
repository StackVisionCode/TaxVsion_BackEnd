using BuildingBlocks.Results;
using BuildingBlocks.Tenancy;
using Microsoft.Extensions.Options;
using TaxVision.Auth.Application.Abstractions;
using TaxVision.Auth.Application.Common;
using TaxVision.Auth.Application.Users.Commands;
using TaxVision.Auth.Domain.RefreshTokens;
using TaxVision.Auth.Domain.Tenants;
using TaxVision.Auth.Domain.Users;
using TaxVision.Auth.Infrastructure.Security;

namespace TaxVision.Auth.Tests.Application;

/// <summary>
/// CP-03 (D-12 y D-78): mientras la oficina está bloqueada por impago o por prueba vencida, su TenantAdmin conserva
/// la sesión normal (para pagar) y el token lleva la marca que le abre las exportaciones. Nadie más la recibe.
/// </summary>
public sealed class BlockedOfficeExportTokenTests
{
    private const string Password = "blocked-pass";

    [Fact]
    public async Task The_admin_of_a_blocked_office_gets_the_export_mark_on_sign_in_and_refresh()
    {
        var world = new World();

        var issued = await world.StartAsync(world.Admin);
        Assert.True(world.Jwt.BlockedOfficeExport.Last());
        Assert.False(world.Jwt.ExportOnly.Last());

        var refreshed = await world.RefreshAsync(issued.RefreshToken);
        Assert.True(refreshed.IsSuccess);
        Assert.True(world.Jwt.BlockedOfficeExport.Last());
    }

    [Fact]
    public async Task Reauthentication_keeps_the_export_mark()
    {
        var world = new World();
        var issued = await world.StartAsync(world.Admin);

        var result = await world.ReauthenticateAsync(issued.SessionId);

        Assert.True(result.IsSuccess);
        Assert.True(world.Jwt.BlockedOfficeExport.Last());
    }

    [Fact]
    public async Task An_office_that_pays_loses_the_mark_on_the_next_refresh()
    {
        var world = new World();
        var issued = await world.StartAsync(world.Admin);

        world.Tenant.SetBillingAccess(false, null);
        await world.RefreshAsync(issued.RefreshToken);

        Assert.False(world.Jwt.BlockedOfficeExport.Last());
    }

    [Fact]
    public async Task Employees_and_the_flag_off_get_no_mark()
    {
        var world = new World();
        await world.StartAsync(world.Employee);
        Assert.False(world.Jwt.BlockedOfficeExport.Last());

        var off = new World(enabled: false);
        await off.StartAsync(off.Admin);
        Assert.False(off.Jwt.BlockedOfficeExport.Last());
    }

    private sealed class World
    {
        public Tenant Tenant { get; }
        public User Admin { get; }
        public User Employee { get; }
        public InMemoryTenantRegistry Tenants { get; } = new();
        public InMemoryUserRepository Users { get; } = new();
        public InMemorySessionRepository Sessions { get; } = new();
        public CapturingJwtTokenGenerator Jwt { get; } = new();
        public PredictableTokenService TokenService { get; } = new();
        public FakeAuthAuditWriter Audit { get; } = new();
        public IAuthSessionIssuer Issuer { get; }
        public ApplicationAccessGate Access { get; }

        public World(bool enabled = true)
        {
            Tenant = Tenant.Register(Guid.NewGuid(), "Blocked", "blocked", TenantKind.Customer, "Etc/UTC").Value;
            Tenant.SetBillingAccess(true, "Expired");
            Tenants.Add(Tenant);
            Admin = User.Register(
                Tenant.Id,
                "Ada",
                "Admin",
                "admin@blocked.test",
                $"hashed:{Password}",
                UserActorType.TenantAdmin
            ).Value;
            Employee = User.Register(
                Tenant.Id,
                "Eve",
                "Staff",
                "staff@blocked.test",
                $"hashed:{Password}",
                UserActorType.TenantEmployee
            ).Value;
            Users.Add(Admin);
            Users.Add(Employee);
            var window = new ClosedTenantExportWindow(
                Options.Create(new ClosedTenantExportOptions { Enabled = enabled })
            );
            Issuer = new AuthSessionIssuer(
                Sessions,
                TokenService,
                Jwt,
                new FakeRequestContext(),
                Options.Create(new RefreshTokenOptions()),
                new NoMfaRepository(),
                Options.Create(new MfaOptions { Enforced = false }),
                new NoSessionLocationResolver(),
                new FixedOperatorAttestation(),
                Tenants,
                window
            );
            Access = ApplicationAccessTestKit.Gate(exportWindow: window);
        }

        public Task<IssuedTokens> StartAsync(User user) =>
            Issuer.StartSessionAsync(user, "UTC", [], ["pwd"], "Chrome", SessionSurface.Workspace);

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

        public Task<Result<ReauthenticateResponse>> ReauthenticateAsync(Guid sessionId) =>
            ReauthenticateHandler.Handle(
                new ReauthenticateCommand(Admin.Id, sessionId, SessionSurface.Workspace, Password, null),
                Users,
                new NoUserLoginLock(),
                Tenants,
                Sessions,
                new NoRolesRepository(),
                new PrefixedPasswordHasher(),
                new NoMfaRepository(),
                Options.Create(new MfaOptions { Enforced = false }),
                // Sin TOTP confirmado el step-up no pide código.
                null!,
                null!,
                TokenService,
                Jwt,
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
