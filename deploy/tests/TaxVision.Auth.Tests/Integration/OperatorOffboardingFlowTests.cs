using BuildingBlocks.Authorization;
using BuildingBlocks.Messaging.AuthIntegrationEvents;
using BuildingBlocks.Messaging.PlatformIntegrationEvents;
using BuildingBlocks.Tenancy;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using TaxVision.Auth.Application.Abstractions;
using TaxVision.Auth.Application.Common;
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
/// V2-F9-L02 contra SQL Server: la baja de un operador (offboard) lo deja inactivo, revoca en la base sus sesiones y
/// refresh tokens, niega su sesión en curso (denylist del access token), publica la baja (las proyecciones de permisos
/// de los servicios la aplican) y deja la auditoría del operador con el motivo. Un segundo intento no audita nada.
/// </summary>
[Collection(PlatformOperatorsCollection.Name)]
public sealed class OperatorOffboardingFlowTests : IAsyncLifetime
{
    private const string Reason = "Left the support team this week";

    private User _owner = null!;
    private User _operator = null!;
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
        _operator = User.Register(
            PlatformTenant.Id,
            "Carlos",
            "Diaz",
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
        db.Users.AddRange(_owner, _operator);
        db.Roles.Add(_role);
        await db.SaveChangesAsync();
        await new RoleRepository(db).ReplaceUserRolesAsync(_operator.Id, [_role.Id], _owner.Id);
        await db.SaveChangesAsync();
    }

    public async Task DisposeAsync()
    {
        await using var db = NewContext();
        var ids = new[] { _owner.Id, _operator.Id };
        await db.RefreshTokens.IgnoreQueryFilters().Where(t => ids.Contains(t.UserId)).ExecuteDeleteAsync();
        await db.UserSessions.IgnoreQueryFilters().Where(s => ids.Contains(s.UserId)).ExecuteDeleteAsync();
        await db.UserRoles.Where(link => ids.Contains(link.UserId)).ExecuteDeleteAsync();
        await db.Users.IgnoreQueryFilters().Where(user => ids.Contains(user.Id)).ExecuteDeleteAsync();
        await db.Roles.IgnoreQueryFilters().Where(role => role.Id == _role.Id).ExecuteDeleteAsync();
    }

    [Fact(Timeout = 120_000)]
    public async Task Offboarding_revokes_sessions_and_takes_permissions_away()
    {
        Guid sessionId;
        await using (var db = NewContext())
        {
            var user = await db.Users.SingleAsync(u => u.Id == _operator.Id);
            var jwt = new CapturingJwtTokenGenerator();
            await Issuer(db, jwt).StartSessionAsync(user, "UTC", [], ["pwd"], "Chrome", SessionSurface.Workspace);
            await db.SaveChangesAsync();
            sessionId = (await db.UserSessions.SingleAsync(s => s.UserId == _operator.Id)).Id;
        }

        var bus = new FakeMessageBus();
        var denylist = new RecordingAccessTokenDenylist();
        var first = await DeactivateAsync(bus, denylist);
        var second = await DeactivateAsync(bus, denylist);

        Assert.True(first.IsSuccess, first.IsFailure ? first.Error.Message : null);
        Assert.True(second.IsSuccess, second.IsFailure ? second.Error.Message : null);

        await using var check = NewContext();
        Assert.False((await check.Users.IgnoreQueryFilters().SingleAsync(u => u.Id == _operator.Id)).IsActive);
        var sessions = await check.UserSessions.IgnoreQueryFilters().Where(s => s.UserId == _operator.Id).ToListAsync();
        var refresh = await check.RefreshTokens.IgnoreQueryFilters().Where(t => t.UserId == _operator.Id).ToListAsync();
        Assert.NotEmpty(sessions);
        Assert.NotEmpty(refresh);
        Assert.All(sessions, s => Assert.NotNull(s.RevokedAtUtc));
        Assert.All(refresh, t => Assert.NotNull(t.RevokedAtUtc));
        Assert.Contains(sessionId, denylist.Denied);

        Assert.Equal(_operator.Id, Assert.Single(bus.Published.OfType<UserDeactivatedIntegrationEvent>()).UserId);
        var audit = Assert.Single(bus.Published.OfType<PlatformOperatorActionRecordedIntegrationEvent>());
        Assert.Equal(OperatorLifecycleHandlers.DeactivatedAction, audit.Action);
        Assert.Equal(_operator.Id.ToString(), audit.ResourceId);
        Assert.Equal(Reason, audit.Reason);
    }

    private async Task<BuildingBlocks.Results.Result> DeactivateAsync(
        FakeMessageBus bus,
        RecordingAccessTokenDenylist denylist
    )
    {
        await using var db = NewContext();
        await using var transaction = await db.Database.BeginTransactionAsync();
        var result = await DeactivateOperatorHandler.Handle(
            new DeactivateOperatorCommand(_operator.Id, _owner.Id, Reason),
            new UserRepository(db),
            new NoLock(),
            new SessionAccessCutoff(new SessionRepository(db), denylist, new RecordingSessionRevocationPublisher()),
            new FakeAuthAuditWriter(),
            new FakeRequestContext(),
            new FakeCorrelationContext(),
            Options.Create(new PlatformAuditOptions { Enabled = true }),
            db,
            bus,
            new InMemoryCredentialTokenRepository(),
            PortalAccountsTestKit.Open(),
            new PlatformOwners(db),
            CancellationToken.None
        );
        await transaction.CommitAsync();
        return result;
    }

    private static AuthSessionIssuer Issuer(AuthDbContext db, CapturingJwtTokenGenerator jwt) =>
        new(
            new SessionRepository(db),
            new PredictableTokenService(),
            jwt,
            new FakeRequestContext(),
            Options.Create(new RefreshTokenOptions()),
            new MfaRepository(db),
            Options.Create(new MfaOptions { Enforced = false }),
            new NoSessionLocationResolver(),
            new FixedOperatorAttestation()
        );

    private static AuthDbContext NewContext() =>
        new(
            new DbContextOptionsBuilder<AuthDbContext>().UseSqlServer(AuthIntegrationDatabase.ConnectionString).Options,
            new PlatformTenantContext()
        );

    private sealed class NoLock : ITenantAdminLock
    {
        public Task AcquireAsync(Guid tenantId, CancellationToken ct) => Task.CompletedTask;
    }

    private sealed class PlatformTenantContext : ITenantContext
    {
        public Guid TenantId => PlatformTenant.Id;
        public bool HasTenant => true;

        public void SetTenant(Guid id) { }
    }
}
