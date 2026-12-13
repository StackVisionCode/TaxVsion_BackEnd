using System.Reflection;
using BuildingBlocks.Messaging.AuthIntegrationEvents;
using BuildingBlocks.Results;
using TaxVision.Auth.Application.Abstractions;
using TaxVision.Auth.Application.Common;
using TaxVision.Auth.Application.Users.Commands;
using TaxVision.Auth.Domain.Roles;
using TaxVision.Auth.Domain.Sessions;
using TaxVision.Auth.Domain.Users;

namespace TaxVision.Auth.Tests.Application;

/// <summary>Dar o quitar el rol "Tenant Admin" cambia de verdad quién administra la oficina.</summary>
public sealed class OfficeAdministratorRoleChangeTests
{
    private static readonly Guid TenantId = Guid.NewGuid();

    private readonly InMemoryUserRepository _users = new();
    private readonly InMemorySessionRepository _sessions = new();
    private readonly RecordingAccessTokenDenylist _denylist = new();
    private readonly CountingLock _lock = new();
    private readonly FakeUnitOfWork _unitOfWork = new();
    private readonly FakeMessageBus _bus = new();
    private readonly Role _adminRole = Role.Create(TenantId, Role.SystemTenantAdmin, null, isSystem: true).Value;
    private readonly Role _employeeRole = Role.Create(TenantId, Role.SystemEmployee, null, isSystem: true).Value;

    [Fact]
    public async Task Removing_the_admin_role_turns_the_user_into_an_employee_and_ends_the_sessions()
    {
        var owner = Add(UserActorType.TenantAdmin, onboardingId: Guid.NewGuid());
        var admin = Add(UserActorType.TenantAdmin);
        var session = UserSession.Start(TenantId, admin.Id, "Chrome", "agent", "203.0.113.10");
        await _sessions.AddSessionAsync(session);

        var result = await AssignAsync(admin, owner, _employeeRole);

        Assert.True(result.IsSuccess, result.IsFailure ? result.Error.Message : null);
        Assert.Equal(UserActorType.TenantEmployee, admin.ActorType);
        Assert.Equal(
            "TenantEmployee",
            Assert.Single(_bus.Published.OfType<UserRolesChangedIntegrationEvent>()).ActorType
        );
        Assert.Equal([session.Id], _denylist.Denied);
        Assert.Single(_bus.Published.OfType<SessionEndedIntegrationEvent>());
        Assert.Equal(1, _lock.Acquired);
    }

    [Fact]
    public async Task Leaving_an_admin_without_roles_also_removes_the_admin_power()
    {
        var owner = Add(UserActorType.TenantAdmin, onboardingId: Guid.NewGuid());
        var admin = Add(UserActorType.TenantAdmin);

        var result = await AssignAsync(admin, owner);

        Assert.True(result.IsSuccess);
        Assert.Equal(UserActorType.TenantEmployee, admin.ActorType);
    }

    [Fact]
    public async Task An_administrator_can_make_an_employee_administrator()
    {
        var owner = Add(UserActorType.TenantAdmin, onboardingId: Guid.NewGuid());
        var employee = Add(UserActorType.TenantEmployee);

        var result = await AssignAsync(employee, owner, _adminRole);

        Assert.True(result.IsSuccess, result.IsFailure ? result.Error.Message : null);
        Assert.Equal(UserActorType.TenantAdmin, employee.ActorType);
        Assert.False(employee.IsOwner);
        Assert.Equal("TenantAdmin", Assert.Single(_bus.Published.OfType<UserRolesChangedIntegrationEvent>()).ActorType);
    }

    [Theory]
    [InlineData(UserActorType.TenantAdmin)]
    [InlineData(UserActorType.TenantEmployee)]
    public async Task An_employee_with_role_management_cannot_give_or_take_the_admin_role(UserActorType targetType)
    {
        Add(UserActorType.TenantAdmin, onboardingId: Guid.NewGuid());
        var employee = Add(UserActorType.TenantEmployee);
        var target = Add(targetType);

        var result = await AssignAsync(
            target,
            employee,
            targetType == UserActorType.TenantAdmin ? _employeeRole : _adminRole
        );

        Assert.Equal("User.Hierarchy", result.Error.Code);
        Assert.Equal(targetType, target.ActorType);
        Assert.Equal(0, _unitOfWork.SaveChangesCallCount);
        Assert.Empty(_bus.Published);
    }

    [Fact]
    public async Task The_last_administrator_keeps_the_role()
    {
        var caller = Add(UserActorType.TenantAdmin);
        var admin = Add(UserActorType.TenantAdmin);
        Assert.True(caller.Deactivate(admin.Id, DateTime.UtcNow).IsSuccess);

        var result = await AssignAsync(admin, caller, _employeeRole);

        Assert.Equal("User.LastAdmin", result.Error.Code);
        Assert.Equal(UserActorType.TenantAdmin, admin.ActorType);
    }

    [Fact]
    public async Task Keeping_the_admin_role_changes_nothing_else()
    {
        var owner = Add(UserActorType.TenantAdmin, onboardingId: Guid.NewGuid());
        var admin = Add(UserActorType.TenantAdmin);
        await _sessions.AddSessionAsync(UserSession.Start(TenantId, admin.Id, "Chrome", "agent", "203.0.113.10"));

        var result = await AssignAsync(admin, owner, _adminRole);

        Assert.True(result.IsSuccess);
        Assert.Equal(UserActorType.TenantAdmin, admin.ActorType);
        Assert.Empty(_denylist.Denied);
    }

    // Un rol propio de la oficina hecho para administradores conserva el cargo, pero no lo regala.
    [Fact]
    public async Task A_custom_administrator_role_keeps_an_admin_but_does_not_promote_an_employee()
    {
        var owner = Add(UserActorType.TenantAdmin, onboardingId: Guid.NewGuid());
        var admin = Add(UserActorType.TenantAdmin);
        var employee = Add(UserActorType.TenantEmployee);
        var custom = Role.Create(TenantId, "Office managers", null, targetActorType: UserActorType.TenantAdmin).Value;

        Assert.True((await AssignAsync(admin, owner, custom)).IsSuccess);
        Assert.True((await AssignAsync(employee, owner, custom)).IsSuccess);

        Assert.Equal(UserActorType.TenantAdmin, admin.ActorType);
        Assert.Equal(UserActorType.TenantEmployee, employee.ActorType);
    }

    private User Add(UserActorType actorType, Guid? onboardingId = null)
    {
        var user = User.Register(
            TenantId,
            "Ana",
            "Diaz",
            $"{Guid.NewGuid():N}@example.com",
            "hash",
            actorType,
            onboardingId: onboardingId
        ).Value;
        _users.Add(user);
        return user;
    }

    private Task<Result> AssignAsync(User target, User caller, params Role[] roles) =>
        AssignUserRolesHandler.Handle(
            new AssignUserRolesCommand(TenantId, target.Id, roles.Select(role => role.Id).ToList(), caller.Id),
            _users,
            OfficeRoles.With(roles),
            _lock,
            new SessionAccessCutoff(_sessions, _denylist, new SilentRevocations()),
            new FakeAuthAuditWriter(),
            new FakeRequestContext(),
            new FakeCorrelationContext(),
            _unitOfWork,
            _bus,
            NoPlatformOwners.Instance,
            CancellationToken.None
        );

    private sealed class CountingLock : ITenantAdminLock
    {
        public int Acquired { get; private set; }

        public Task AcquireAsync(Guid tenantId, CancellationToken ct)
        {
            Acquired++;
            return Task.CompletedTask;
        }
    }

    private sealed class SilentRevocations : ISessionRevocationPublisher
    {
        public Task PublishRevokedAsync(
            Guid tenantId,
            Guid userId,
            Guid sessionId,
            string reason,
            CancellationToken ct = default
        ) => Task.CompletedTask;
    }

    public class OfficeRoles : DispatchProxy
    {
        private IReadOnlyList<Role> _roles = [];

        public static IRoleRepository With(IReadOnlyList<Role> roles)
        {
            var proxy = Create<IRoleRepository, OfficeRoles>();
            ((OfficeRoles)(object)proxy)._roles = roles;
            return proxy;
        }

        protected override object? Invoke(MethodInfo? targetMethod, object?[]? args) =>
            targetMethod!.Name switch
            {
                nameof(IRoleRepository.GetByIdsAsync) => Task.FromResult(_roles),
                nameof(IRoleRepository.GetPermissionsCatalogAsync) => Task.FromResult<IReadOnlyList<Permission>>([]),
                nameof(IRoleRepository.GetDeniedPermissionIdsAsync) => Task.FromResult<IReadOnlyList<Guid>>([]),
                nameof(IRoleRepository.ReplaceUserRolesAsync) => Task.CompletedTask,
                _ => throw new NotSupportedException(targetMethod.Name),
            };
    }
}
