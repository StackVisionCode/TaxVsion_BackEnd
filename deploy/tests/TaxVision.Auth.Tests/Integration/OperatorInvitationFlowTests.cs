using BuildingBlocks.Authorization;
using BuildingBlocks.Messaging.AuthIntegrationEvents;
using BuildingBlocks.Messaging.PlatformIntegrationEvents;
using BuildingBlocks.Tenancy;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using TaxVision.Auth.Application.Abstractions;
using TaxVision.Auth.Application.Common;
using TaxVision.Auth.Application.Invitations.Commands;
using TaxVision.Auth.Application.Operators.Commands;
using TaxVision.Auth.Domain.Mfa;
using TaxVision.Auth.Domain.RefreshTokens;
using TaxVision.Auth.Domain.Roles;
using TaxVision.Auth.Domain.Users;
using TaxVision.Auth.Infrastructure.Persistence;
using TaxVision.Auth.Infrastructure.Persistence.Repositories;
using TaxVision.Auth.Infrastructure.Security;
using TaxVision.Auth.Tests.Application;

namespace TaxVision.Auth.Tests.Integration;

/// <summary>
/// V2-F1-L10 contra SQL Server: invitación de operador con un rol de plataforma, aceptación con clave propia y primer
/// inicio de sesión que solo entrega el token de enrolamiento MFA. Auditoría de operador en cada paso.
/// </summary>
[Collection(PlatformOperatorsCollection.Name)]
public sealed class OperatorInvitationFlowTests : IAsyncLifetime
{
    private const string Password = "Str0ng-Passw0rd!";
    private readonly string _email = $"op{Guid.NewGuid():N}"[..14] + "@example.test";
    private readonly SequentialInvitationTokenService _tokens = new();
    private User _owner = null!;
    private Role _role = null!;

    public async Task InitializeAsync()
    {
        _owner = User.Register(
            PlatformTenant.Id,
            "Olga",
            "Owner",
            $"{Guid.NewGuid():N}@example.test",
            "hash",
            UserActorType.PlatformAdmin
        ).Value;
        _role = Role.Create(
            PlatformTenant.Id,
            $"Ops {Guid.NewGuid():N}"[..20],
            null,
            targetActorType: UserActorType.PlatformAdmin
        ).Value;
        _role.SetPermissions([PermissionCatalog.IdOf(PlatformPermissions.AuditRead)]);
        await using var db = NewContext();
        db.Users.Add(_owner);
        db.Roles.Add(_role);
        await db.SaveChangesAsync();
    }

    public async Task DisposeAsync()
    {
        await using var db = NewContext();
        var userIds = await db
            .Users.IgnoreQueryFilters()
            .Where(user => user.Id == _owner.Id || user.Email == _email)
            .Select(user => user.Id)
            .ToListAsync();
        await db.UserRoles.Where(link => userIds.Contains(link.UserId)).ExecuteDeleteAsync();
        await db.Invitations.IgnoreQueryFilters().Where(invitation => invitation.Email == _email).ExecuteDeleteAsync();
        await db.Users.IgnoreQueryFilters().Where(user => userIds.Contains(user.Id)).ExecuteDeleteAsync();
        await db.Roles.IgnoreQueryFilters().Where(role => role.Id == _role.Id).ExecuteDeleteAsync();
    }

    [Fact]
    public async Task Invite_accept_and_first_login_requires_mfa_enrollment()
    {
        var bus = new FakeMessageBus();

        var invited = await InviteAsync(bus);
        Assert.True(invited.IsSuccess, invited.IsFailure ? invited.Error.Message : null);
        var created = Assert.Single(bus.Published.OfType<InvitationCreatedIntegrationEvent>());

        var accepted = await AcceptAsync(created.RawToken!, bus);
        Assert.True(accepted.IsSuccess, accepted.IsFailure ? accepted.Error.Message : null);

        await using var db = NewContext();
        var newOperator = await db.Users.SingleAsync(user => user.Email == _email);
        Assert.Equal(UserActorType.PlatformAdmin, newOperator.ActorType);
        Assert.Equal([_role.Id], (await new RoleRepository(db).GetUserRolesAsync(newOperator.Id)).Select(r => r.Id));

        var jwt = new CapturingJwtTokenGenerator();
        await Issuer(db, jwt).StartSessionAsync(newOperator, "UTC", [], ["pwd"], "Chrome", SessionSurface.Workspace);
        Assert.True(Assert.Single(jwt.Issued).MfaEnrollmentOnly);

        var actions = bus.Published.OfType<PlatformOperatorActionRecordedIntegrationEvent>().Select(a => a.Action);
        Assert.Equal([OperatorInvitationHandlers.InvitedAction, OperatorInvitationHandlers.AcceptedAction], actions);
    }

    private async Task<BuildingBlocks.Results.Result<OperatorInvitationResponse>> InviteAsync(FakeMessageBus bus)
    {
        await using var db = NewContext();
        await using var transaction = await db.Database.BeginTransactionAsync();
        var limits = new InMemoryPlanLimitsStore();
        var result = await InviteOperatorHandler.Handle(
            new InviteOperatorCommand(_owner.Id, _email, "Carlos", "Diaz", [_role.Id], "New support agent for nights"),
            new UserRepository(db),
            new TenantRegistry(db),
            new InvitationRepository(db),
            _tokens,
            new NullAccountTokenProtector(),
            new RoleRepository(db),
            limits,
            new FakeAuthAuditWriter(),
            new FakeRequestContext(),
            new FakeCorrelationContext(),
            Options.Create(new InvitationOptions()),
            AuditOn(),
            db,
            bus,
            ApplicationAccessTestKit.Gate(limits),
            PortalAccountsTestKit.Guard(limits, new FixedPortalAccountCounts(0, 0)),
            new PlatformOwnerGuardTests.FakePlatformOwners([_owner.Id], activeCount: 2),
            CancellationToken.None
        );
        await transaction.CommitAsync();
        return result;
    }

    private async Task<BuildingBlocks.Results.Result<TaxVision.Auth.Application.Users.UserResponse>> AcceptAsync(
        string rawToken,
        FakeMessageBus bus
    )
    {
        await using var db = NewContext();
        await using var transaction = await db.Database.BeginTransactionAsync();
        var result = await AcceptInvitationHandler.Handle(
            new AcceptInvitationCommand(rawToken, "Carlos", "Diaz", Password),
            new InvitationRepository(db),
            _tokens,
            new UserRepository(db),
            new TenantRegistry(db),
            new PrefixHasher(),
            new RoleRepository(db),
            new PermissiveLoginThrottler(),
            new FakeAuthAuditWriter(),
            new FakeRequestContext(),
            db,
            bus,
            new FakeCorrelationContext(),
            ApplicationAccessTestKit.Gate(),
            PortalAccountsTestKit.Open(),
            AuditOn(),
            new FixedBreachCheck(false),
            CancellationToken.None
        );
        await transaction.CommitAsync();
        return result;
    }

    private static AuthSessionIssuer Issuer(AuthDbContext db, CapturingJwtTokenGenerator jwt) =>
        new(
            new InMemorySessionRepository(),
            new PredictableTokenService(),
            jwt,
            new FakeRequestContext(),
            Options.Create(new RefreshTokenOptions()),
            new MfaRepository(db),
            Options.Create(new MfaOptions { Enforced = true }),
            new NoSessionLocationResolver(),
            new FixedOperatorAttestation()
        );

    private static IOptions<PlatformAuditOptions> AuditOn() =>
        Options.Create(new PlatformAuditOptions { Enabled = true });

    private static AuthDbContext NewContext() =>
        new(
            new DbContextOptionsBuilder<AuthDbContext>().UseSqlServer(AuthIntegrationDatabase.ConnectionString).Options,
            new PlatformTenantContext()
        );

    private sealed class PrefixHasher : IPasswordHasher
    {
        public bool NeedsRehash(string hash) => false;

        public string Hash(string password) => $"hashed:{password}";

        public bool Verify(string password, string hash) => hash == Hash(password);
    }

    private sealed class PlatformTenantContext : ITenantContext
    {
        public Guid TenantId => PlatformTenant.Id;
        public bool HasTenant => true;

        public void SetTenant(Guid id) { }
    }
}
