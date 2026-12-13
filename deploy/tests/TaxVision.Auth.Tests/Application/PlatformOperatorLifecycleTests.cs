using System.Reflection;
using BuildingBlocks.Messaging.AuthIntegrationEvents;
using BuildingBlocks.Messaging.PlatformIntegrationEvents;
using BuildingBlocks.Results;
using BuildingBlocks.Tenancy;
using Microsoft.Extensions.Options;
using TaxVision.Auth.Application.Abstractions;
using TaxVision.Auth.Application.Common;
using TaxVision.Auth.Application.Operators.Commands;
using TaxVision.Auth.Domain.RefreshTokens;
using TaxVision.Auth.Domain.Roles;
using TaxVision.Auth.Domain.Users;

namespace TaxVision.Auth.Tests.Application;

/// <summary>V2-F1-L11: baja, reactivación y cambio de roles de operadores, con la guardia del Owner y auditoría.</summary>
public sealed class PlatformOperatorLifecycleTests
{
    private const string Reason = "Left the support team this week";

    private readonly AccountSessionFixture _world = new(UserActorType.PlatformAdmin);
    private readonly FakeMessageBus _bus = new();
    private readonly User _target;

    public PlatformOperatorLifecycleTests()
    {
        _target = User.Register(
            PlatformTenant.Id,
            "Carlos",
            "Diaz",
            "carlos@example.com",
            "hashed:secret",
            UserActorType.PlatformAdmin
        ).Value;
        _world.Users.Add(_target);
    }

    [Fact]
    public async Task Cannot_deactivate_last_owner()
    {
        var owners = new PlatformOwnerGuardTests.FakePlatformOwners([_world.Admin.Id, _target.Id], activeCount: 1);

        var result = await DeactivateAsync(_target.Id, owners);

        Assert.Equal(PlatformOwnerGuard.LastOwner.Code, result.Error.Code);
        Assert.True(_target.IsActive);
    }

    [Fact]
    public async Task Cannot_deactivate_self()
    {
        var result = await DeactivateAsync(_world.Admin.Id, NoPlatformOwners.Instance);

        Assert.Equal("User.SelfAction", result.Error.Code);
        Assert.True(_world.Admin.IsActive);
    }

    [Fact]
    public async Task Administrator_cannot_deactivate_owner()
    {
        var owners = new PlatformOwnerGuardTests.FakePlatformOwners([_target.Id], activeCount: 2);

        var result = await DeactivateAsync(_target.Id, owners);

        Assert.Equal(PlatformOwnerGuard.OwnerTargetRequiresOwner.Code, result.Error.Code);
        Assert.True(_target.IsActive);
    }

    [Fact]
    public async Task Deactivation_requires_a_reason()
    {
        var result = await DeactivateAsync(_target.Id, NoPlatformOwners.Instance, reason: null);

        Assert.Equal("Platform.ReasonInvalid", result.Error.Code);
        Assert.True(_target.IsActive);
    }

    [Fact]
    public async Task Office_users_are_not_operators()
    {
        var office = User.Register(
            Guid.NewGuid(),
            "Eva",
            "Staff",
            "eva@example.com",
            "hash",
            UserActorType.TenantEmployee
        ).Value;
        _world.Users.Add(office);

        var result = await DeactivateAsync(office.Id, NoPlatformOwners.Instance);

        Assert.Equal("User.NotFound", result.Error.Code);
        Assert.True(office.IsActive);
    }

    [Fact]
    public async Task Deactivation_revokes_sessions_and_publishes_event()
    {
        await _world.Issuer.StartSessionAsync(_target, "UTC", [], ["pwd"], null, SessionSurface.Workspace);

        var result = await DeactivateAsync(_target.Id, NoPlatformOwners.Instance);

        Assert.True(result.IsSuccess, result.IsFailure ? result.Error.Message : null);
        Assert.False(_target.IsActive);
        Assert.Equal(_target.Id, Assert.Single(_bus.Published.OfType<UserDeactivatedIntegrationEvent>()).UserId);
        Assert.Equal(_target.Id, Assert.Single(_bus.Published.OfType<SessionEndedIntegrationEvent>()).UserId);
        var audit = Assert.Single(_bus.Published.OfType<PlatformOperatorActionRecordedIntegrationEvent>());
        Assert.Equal(OperatorLifecycleHandlers.DeactivatedAction, audit.Action);
        Assert.Equal(_target.Id.ToString(), audit.ResourceId);
        Assert.Equal(Reason, audit.Reason);
    }

    [Fact]
    public async Task Deactivating_an_inactive_operator_records_nothing()
    {
        Assert.True(_target.Deactivate(_world.Admin.Id, DateTime.UtcNow).IsSuccess);

        var result = await DeactivateAsync(_target.Id, NoPlatformOwners.Instance);

        Assert.True(result.IsSuccess);
        Assert.Empty(_bus.Published);
    }

    [Fact]
    public async Task Reactivation_records_operator_audit()
    {
        Assert.True(_target.Deactivate(_world.Admin.Id, DateTime.UtcNow).IsSuccess);

        var result = await ReactivateOperatorHandler.Handle(
            new ReactivateOperatorCommand(_target.Id, _world.Admin.Id, Reason),
            _world.Users,
            new InMemoryInvitationRepository(),
            new InMemoryPlanLimitsStore(),
            _world.Audit,
            _world.Request,
            _world.Correlation,
            AuditOn,
            _world.UnitOfWork,
            _bus,
            PortalAccountsTestKit.Open(),
            NoPlatformOwners.Instance,
            CancellationToken.None
        );

        Assert.True(result.IsSuccess, result.IsFailure ? result.Error.Message : null);
        Assert.True(_target.IsActive);
        var audit = Assert.Single(_bus.Published.OfType<PlatformOperatorActionRecordedIntegrationEvent>());
        Assert.Equal(OperatorLifecycleHandlers.ReactivatedAction, audit.Action);
    }

    // Solo un Owner actúa sobre otro Owner, también al reactivarlo.
    [Fact]
    public async Task Administrator_cannot_reactivate_an_owner()
    {
        Assert.True(_target.Deactivate(_world.Admin.Id, DateTime.UtcNow).IsSuccess);

        var result = await ReactivateOperatorHandler.Handle(
            new ReactivateOperatorCommand(_target.Id, _world.Admin.Id, Reason),
            _world.Users,
            new InMemoryInvitationRepository(),
            new InMemoryPlanLimitsStore(),
            _world.Audit,
            _world.Request,
            _world.Correlation,
            AuditOn,
            _world.UnitOfWork,
            _bus,
            PortalAccountsTestKit.Open(),
            new PlatformOwnerGuardTests.FakePlatformOwners([_target.Id], activeCount: 1),
            CancellationToken.None
        );

        Assert.Equal(PlatformOwnerGuard.OwnerTargetRequiresOwner.Code, result.Error.Code);
        Assert.False(_target.IsActive);
    }

    // Un operador que no es Owner no asigna un rol con permisos que él no tiene.
    [Fact]
    public async Task A_non_owner_cannot_assign_a_role_above_their_own_permissions()
    {
        var role = SupportRole();

        var result = await ChangeRolesAsync([role.Id], role);

        Assert.Equal(PlatformGrantCeiling.AboveOwn.Code, result.Error.Code);
        Assert.Empty(_bus.Published);
    }

    [Fact]
    public async Task Changing_roles_requires_at_least_one_role()
    {
        var result = await ChangeRolesAsync([], SupportRole());

        Assert.Equal(OperatorInvitationHandlers.RoleRequired.Code, result.Error.Code);
        Assert.Empty(_bus.Published);
    }

    [Fact]
    public async Task Changing_roles_never_grants_the_owner_role()
    {
        var owner = Role.Create(PlatformTenant.Id, Role.SystemPlatformOwner, null, isSystem: true).Value;

        var result = await ChangeRolesAsync([owner.Id], owner);

        Assert.Equal(PlatformOwnerGuard.OwnerViaDedicatedEndpoint.Code, result.Error.Code);
        Assert.Empty(_bus.Published);
    }

    [Fact]
    public async Task Changing_roles_records_operator_audit()
    {
        var role = SupportRole();

        var result = await ChangeRolesAsync(
            [role.Id],
            role,
            new PlatformOwnerGuardTests.FakePlatformOwners([_world.Admin.Id], activeCount: 2)
        );

        Assert.True(result.IsSuccess, result.IsFailure ? result.Error.Message : null);
        Assert.Single(_bus.Published.OfType<UserRolesChangedIntegrationEvent>());
        var audit = Assert.Single(_bus.Published.OfType<PlatformOperatorActionRecordedIntegrationEvent>());
        Assert.Equal(OperatorLifecycleHandlers.RolesChangedAction, audit.Action);
        Assert.Equal(Reason, audit.Reason);
        Assert.Contains(role.Id.ToString(), audit.AfterJson);
    }

    private Task<Result> DeactivateAsync(Guid targetId, IPlatformOwners owners, string? reason = Reason) =>
        DeactivateOperatorHandler.Handle(
            new DeactivateOperatorCommand(targetId, _world.Admin.Id, reason),
            _world.Users,
            new NoLock(),
            new SessionAccessCutoff(_world.Sessions, _world.Denylist, new RecordingSessionRevocationPublisher()),
            _world.Audit,
            _world.Request,
            _world.Correlation,
            AuditOn,
            _world.UnitOfWork,
            _bus,
            new InMemoryCredentialTokenRepository(),
            PortalAccountsTestKit.Open(),
            owners,
            CancellationToken.None
        );

    private Task<Result> ChangeRolesAsync(IReadOnlyList<Guid> roleIds, Role seeded, IPlatformOwners? owners = null) =>
        ChangeOperatorRolesHandler.Handle(
            new ChangeOperatorRolesCommand(_target.Id, _world.Admin.Id, roleIds, Reason),
            _world.Users,
            ReplaceableRoles.Wrap(CreateInvitationTests.SeededRoles.With([seeded], [PlatformPermission])),
            new NoLock(),
            new SessionAccessCutoff(_world.Sessions, _world.Denylist, new RecordingSessionRevocationPublisher()),
            _world.Audit,
            _world.Request,
            _world.Correlation,
            AuditOn,
            _world.UnitOfWork,
            _bus,
            owners ?? NoPlatformOwners.Instance,
            CancellationToken.None
        );

    private static Role SupportRole()
    {
        var role = Role.Create(PlatformTenant.Id, "Support", null, targetActorType: UserActorType.PlatformAdmin).Value;
        Assert.True(role.SetPermissions([PlatformPermission.Id]).IsSuccess);
        return role;
    }

    private static readonly Permission PlatformPermission = Permission.Seed(
        Guid.NewGuid(),
        "platform.config.read",
        "platform",
        "desc",
        isCustomerPortal: false,
        isAssignableByTenant: false,
        platformOnly: true
    );

    private static IOptions<PlatformAuditOptions> AuditOn =>
        Options.Create(new PlatformAuditOptions { Enabled = true });

    /// <summary>Roles sembrados que además aceptan el reemplazo de roles del usuario.</summary>
    public class ReplaceableRoles : DispatchProxy
    {
        private IRoleRepository _inner = null!;

        public static IRoleRepository Wrap(IRoleRepository inner)
        {
            var proxy = Create<IRoleRepository, ReplaceableRoles>();
            ((ReplaceableRoles)(object)proxy)._inner = inner;
            return proxy;
        }

        protected override object? Invoke(MethodInfo? targetMethod, object?[]? args) =>
            targetMethod!.Name == nameof(IRoleRepository.ReplaceUserRolesAsync)
                ? Task.CompletedTask
                : targetMethod.Invoke(_inner, args);
    }

    private sealed class NoLock : ITenantAdminLock
    {
        public Task AcquireAsync(Guid tenantId, CancellationToken ct) => Task.CompletedTask;
    }
}
