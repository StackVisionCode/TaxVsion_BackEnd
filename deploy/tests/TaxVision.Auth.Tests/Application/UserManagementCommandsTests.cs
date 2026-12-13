using BuildingBlocks.Common;
using TaxVision.Auth.Application.Abstractions;
using TaxVision.Auth.Application.Common;
using TaxVision.Auth.Application.Offboarding;
using TaxVision.Auth.Application.Users;
using TaxVision.Auth.Application.Users.Commands;
using TaxVision.Auth.Domain.Audit;
using TaxVision.Auth.Domain.Invitations;
using TaxVision.Auth.Domain.Offboarding;
using TaxVision.Auth.Domain.RefreshTokens;
using TaxVision.Auth.Domain.Roles;
using TaxVision.Auth.Domain.Sessions;
using TaxVision.Auth.Domain.Users;

namespace TaxVision.Auth.Tests.Application;

/// <summary>
/// RBAC hardening follow-up — guardarraíl anti-auto-escalada en <see cref="AssignUserRolesHandler"/>:
/// nada impedía a un TenantAdmin asignarse roles a sí mismo (solo <c>RolePermissionGuard</c>/
/// <c>IsDangerous</c> lo frenaba indirectamente, sin una regla dura). Los fakes de este archivo
/// lanzan en cualquier método de acceso a datos, para probar que el guard corta ANTES de tocar
/// el repositorio — no solo que el resultado final es de error.
/// </summary>
public sealed class UserManagementCommandsTests
{
    private class ThrowingUserRepository : IUserRepository
    {
        public Task<IReadOnlyList<User>> GetActiveStaffForSlotGatingAsync(
            Guid tenantId,
            CancellationToken ct = default
        ) => Task.FromResult<IReadOnlyList<User>>([]);

        public Task<IReadOnlyList<User>> GetActiveByRoleAsync(
            Guid tenantId,
            Guid roleId,
            CancellationToken ct = default
        ) => Task.FromResult<IReadOnlyList<User>>([]);

        public Task<PagedResult<TenantOwnerReconciliationResponse>> ListTenantOwnersForReconciliationAsync(
            int page,
            int size,
            CancellationToken ct = default
        ) => Task.FromResult(new PagedResult<TenantOwnerReconciliationResponse>([], page, size, 0));

        public Task<PagedResult<CustomerPortalAccountReconciliationResponse>> ListPortalAccountsForReconciliationAsync(
            int page,
            int size,
            CancellationToken ct = default
        ) => Task.FromResult(new PagedResult<CustomerPortalAccountReconciliationResponse>([], page, size, 0));

        public Task<PagedResult<StaffUserReconciliationResponse>> ListStaffUsersForReconciliationAsync(
            int page,
            int size,
            CancellationToken ct = default
        ) => Task.FromResult(new PagedResult<StaffUserReconciliationResponse>([], page, size, 0));

        public Task<PagedResult<UserDirectoryReconciliationResponse>> ListUsersForDirectoryReconciliationAsync(
            int page,
            int size,
            CancellationToken ct = default
        ) => Task.FromResult(new PagedResult<UserDirectoryReconciliationResponse>([], page, size, 0));

        private static InvalidOperationException NotExpected() =>
            new("No debería consultarse — el guard debe cortar antes de acceder a datos.");

        public virtual Task<User?> GetByIdAsync(Guid id, CancellationToken ct = default) => throw NotExpected();

        public Task<User?> GetByEmailAsync(
            Guid tenantId,
            string email,
            UserAccountKind kind,
            CancellationToken ct = default
        ) => throw NotExpected();

        public Task<bool> EmailExistsAsync(
            Guid tenantId,
            string email,
            UserAccountKind kind,
            CancellationToken ct = default
        ) => throw NotExpected();

        public Task<User?> GetPortalUserByCustomerAsync(
            Guid tenantId,
            Guid customerId,
            CancellationToken ct = default
        ) => throw new NotSupportedException();

        public Task<User?> GetByOnboardingIdAsync(Guid onboardingId, CancellationToken ct = default) =>
            throw NotExpected();

        public Task<IReadOnlyList<Guid>> GetActiveTenantIdsByEmailAsync(
            string email,
            UserAccountKind kind,
            CancellationToken ct = default
        ) => throw NotExpected();

        public Task AddAsync(User user, CancellationToken ct = default) => throw NotExpected();

        public Task<int> CountActiveAsync(Guid tenantId, CancellationToken ct = default) => throw NotExpected();

        public virtual Task<int> CountActiveAdminsAsync(Guid tenantId, CancellationToken ct = default) =>
            throw NotExpected();

        public Task<User?> GetPrimaryAdminAsync(Guid tenantId, CancellationToken ct = default) => throw NotExpected();

        public Task<(IReadOnlyList<User> Items, int TotalCount)> GetPagedAsync(
            Guid tenantId,
            int page,
            int size,
            string? search,
            bool? isActive,
            Guid? customerId = null,
            UserAccountKind? accountKind = null,
            CancellationToken ct = default
        ) => throw NotExpected();
    }

    private sealed class ThrowingRoleRepository : IRoleRepository
    {
        public Task<IReadOnlyList<UserPermissionDeny>> GetActiveDeniesAsync(
            Guid userId,
            CancellationToken ct = default
        ) => Task.FromResult<IReadOnlyList<UserPermissionDeny>>([]);

        public Task<IReadOnlyList<(Guid UserId, Guid TenantId)>> GetUsersWithExpiredDeniesAsync(
            DateTime nowUtc,
            int take,
            CancellationToken ct = default
        ) => Task.FromResult<IReadOnlyList<(Guid UserId, Guid TenantId)>>([]);

        public Task<int> RemoveExpiredDeniesAsync(Guid userId, DateTime nowUtc, CancellationToken ct = default) =>
            Task.FromResult(0);

        public Task<IReadOnlyDictionary<Guid, IReadOnlyList<Role>>> GetRolesByUsersAsync(
            IReadOnlyCollection<Guid> userIds,
            CancellationToken ct = default
        ) =>
            Task.FromResult<IReadOnlyDictionary<Guid, IReadOnlyList<Role>>>(
                new Dictionary<Guid, IReadOnlyList<Role>>()
            );

        public Task<IReadOnlyDictionary<Guid, IReadOnlyList<Guid>>> GetDeniedPermissionIdsByUsersAsync(
            IReadOnlyCollection<Guid> userIds,
            CancellationToken ct = default
        ) =>
            Task.FromResult<IReadOnlyDictionary<Guid, IReadOnlyList<Guid>>>(
                new Dictionary<Guid, IReadOnlyList<Guid>>()
            );

        private static InvalidOperationException NotExpected() =>
            new("No debería consultarse — el guard anti-auto-escalada debe cortar antes de acceder a datos.");

        public Task<Role?> GetByIdAsync(Guid roleId, CancellationToken ct = default) => throw NotExpected();

        public Task<IReadOnlyList<Role>> GetByTenantAsync(Guid tenantId, CancellationToken ct = default) =>
            throw NotExpected();

        public Task<IReadOnlyList<Role>> GetByIdsAsync(
            Guid tenantId,
            IReadOnlyCollection<Guid> roleIds,
            CancellationToken ct = default
        ) => throw NotExpected();

        public Task AddAsync(Role role, CancellationToken ct = default) => throw NotExpected();

        public Task<bool> NameExistsAsync(Guid tenantId, string name, CancellationToken ct = default) =>
            throw NotExpected();

        public Task<int> CountUsersInRoleAsync(Guid roleId, CancellationToken ct = default) => throw NotExpected();

        public Task<IReadOnlyList<Permission>> GetPermissionsCatalogAsync(CancellationToken ct = default) =>
            throw NotExpected();

        public Task<IReadOnlyList<Role>> GetUserRolesAsync(Guid userId, CancellationToken ct = default) =>
            throw NotExpected();

        public Task<IReadOnlyList<string>> GetEffectivePermissionCodesAsync(
            Guid userId,
            CancellationToken ct = default
        ) => throw NotExpected();

        public Task ReplaceUserRolesAsync(
            Guid userId,
            IReadOnlyCollection<Guid> roleIds,
            Guid? assignedByUserId,
            CancellationToken ct = default
        ) => throw NotExpected();

        public Task EnsureSystemRolesAsync(Guid tenantId, CancellationToken ct = default) => throw NotExpected();

        public Task EnsureSystemRolesCommittedAsync(Guid tenantId, CancellationToken ct = default) =>
            EnsureSystemRolesAsync(tenantId, ct);

        public Task<IReadOnlyList<Guid>> GetDeniedPermissionIdsAsync(Guid userId, CancellationToken ct = default) =>
            Task.FromResult<IReadOnlyList<Guid>>([]);

        public Task ReplaceUserDeniesAsync(
            Guid userId,
            IReadOnlyCollection<PermissionDenyInput> denies,
            Guid? deniedByUserId,
            CancellationToken ct = default
        ) => Task.CompletedTask;

        public Task<Role?> GetSystemRoleAsync(Guid tenantId, string systemRoleName, CancellationToken ct = default) =>
            throw NotExpected();
    }

    private sealed class NoopTenantAdminLock : ITenantAdminLock
    {
        public Task AcquireAsync(Guid tenantId, CancellationToken ct) => Task.CompletedTask;
    }

    private sealed class ThrowingSessionRepository : ISessionRepository
    {
        public Task<IReadOnlyList<UserSession>> GetActiveSessionsByTenantAsync(
            Guid tenantId,
            CancellationToken ct = default
        ) => Task.FromResult<IReadOnlyList<UserSession>>([]);

        private static InvalidOperationException NotExpected() =>
            new("No debería tocarse la sesión — el guard debe cortar antes.");

        public Task AddSessionAsync(UserSession session, CancellationToken ct = default) => throw NotExpected();

        public Task<UserSession?> GetSessionByIdAsync(Guid sessionId, CancellationToken ct = default) =>
            throw NotExpected();

        public Task<IReadOnlyList<UserSession>> GetActiveSessionsByUserAsync(
            Guid userId,
            CancellationToken ct = default
        ) => throw NotExpected();

        public Task AddTokenAsync(RefreshToken token, CancellationToken ct = default) => throw NotExpected();

        public Task<RefreshToken?> GetTokenByHashAsync(string tokenHash, CancellationToken ct = default) =>
            throw NotExpected();

        public Task<int> RevokeSessionAsync(Guid sessionId, string reason, CancellationToken ct = default) =>
            throw NotExpected();

        public Task<int> RevokeSurfaceTokensAsync(
            Guid sessionId,
            SessionSurface surface,
            string reason,
            CancellationToken ct = default
        ) => throw NotExpected();

        public Task<bool> HasActiveChainAsync(Guid sessionId, SessionSurface surface, CancellationToken ct = default) =>
            throw NotExpected();

        public Task<int> RevokeAllForUserAsync(
            Guid userId,
            string reason,
            Guid? exceptSessionId = null,
            CancellationToken ct = default
        ) => throw NotExpected();

        public Task<int> RevokeAllForTenantAsync(Guid tenantId, string reason, CancellationToken ct = default) =>
            throw NotExpected();
    }

    /// <summary>A5 — el anuncio de revocación no debería salir si el guard corta antes.</summary>
    private sealed class ThrowingSessionRevocationPublisher : ISessionRevocationPublisher
    {
        public Task PublishRevokedAsync(
            Guid tenantId,
            Guid userId,
            Guid sessionId,
            string reason,
            CancellationToken ct = default
        ) => throw new InvalidOperationException("No debería anunciarse ninguna revocación — el guard corta antes.");
    }

    private sealed class ThrowingDenylist : IAccessTokenDenylist
    {
        private static InvalidOperationException NotExpected() =>
            new("No debería denylistarse nada — el guard debe cortar antes.");

        public Task DenySessionAsync(Guid sessionId, TimeSpan ttl, CancellationToken ct = default) =>
            throw NotExpected();

        public Task<bool> IsSessionDeniedAsync(Guid sessionId, CancellationToken ct = default) => throw NotExpected();
    }

    private sealed class ThrowingAuthAuditWriter : IAuthAuditWriter
    {
        public Task AddAsync(TaxVision.Auth.Domain.Audit.AuthAuditLog log, CancellationToken ct = default) =>
            throw new InvalidOperationException(
                "No debería escribirse auditoría — el guard anti-auto-escalada debe cortar antes."
            );
    }

    private sealed class ThrowingRequestContext : IRequestContext
    {
        public string? IpAddress => throw new InvalidOperationException("No debería leerse.");
        public string? UserAgent => throw new InvalidOperationException("No debería leerse.");
        public string? ActorType => throw new InvalidOperationException("No debería leerse.");
    }

    private sealed class ThrowingCorrelationContext : BuildingBlocks.Common.ICorrelationContext
    {
        public string CorrelationId => throw new InvalidOperationException("No debería leerse.");

        public void Set(string correlationId) => throw new InvalidOperationException("No debería llamarse.");

        public IDisposable Push(string correlationId) => throw new InvalidOperationException("No debería llamarse.");
    }

    private sealed class ThrowingUnitOfWork : BuildingBlocks.Persistence.IUnitOfWork
    {
        public Task<int> SaveChangesAsync(CancellationToken ct = default) =>
            throw new InvalidOperationException("No debería guardarse — el guard debe cortar antes.");
    }

    /// <summary>
    /// Retirar de la oficina es para quien TRABAJA en ella: reasigna su trabajo a un sucesor, transfiere sus
    /// archivos compartidos, suelta sus conectores y libera su asiento. Un cliente de portal no tiene nada de
    /// eso —ni siquiera asiento—, y su acceso se quita desde su propio perfil. El corte va acá y no solo en
    /// la pantalla: que todo lo demás sea un doble que lanza prueba que nada se tocó.
    /// </summary>
    [Fact]
    public async Task OffboardUserHandler_refuses_to_remove_a_portal_client()
    {
        var tenantId = Guid.NewGuid();
        var client = User.Register(
            tenantId,
            "Ada",
            "Lovelace",
            "ada@cliente.test",
            "hash",
            UserActorType.CustomerPortal,
            customerId: Guid.NewGuid()
        ).Value;

        var result = await OffboardUserHandler.Handle(
            new OffboardUserCommand(tenantId, client.Id, Guid.NewGuid(), SuccessorUserId: null),
            new SingleUserRepository(client),
            new NoopTenantAdminLock(),
            new OffboardingHygiene(
                new InMemoryMfaRepository(),
                new InMemoryInvitationRepository(),
                new AuthAuditTrail(
                    new ThrowingAuthAuditWriter(),
                    new ThrowingRequestContext(),
                    new ThrowingCorrelationContext()
                )
            ),
            new InMemoryOffboardingRunRepository(),
            new SessionAccessCutoff(
                new ThrowingSessionRepository(),
                new ThrowingDenylist(),
                new ThrowingSessionRevocationPublisher()
            ),
            new AuthAuditTrail(
                new ThrowingAuthAuditWriter(),
                new ThrowingRequestContext(),
                new ThrowingCorrelationContext()
            ),
            new ThrowingUnitOfWork(),
            new FakeMessageBus(),
            NoPlatformOwners.Instance,
            CancellationToken.None
        );

        Assert.True(result.IsFailure);
        Assert.Equal("User.PortalClient", result.Error.Code);
    }

    /// <summary>Solo resuelve el usuario objetivo; cualquier otra consulta sigue siendo un fallo del test.</summary>
    private sealed class SingleUserRepository(User user) : ThrowingUserRepository
    {
        public override Task<User?> GetByIdAsync(Guid id, CancellationToken ct = default) =>
            Task.FromResult<User?>(user);
    }

    /// <summary>Varios usuarios por id (el que se retira y su sucesor).</summary>
    private sealed class UsersByIdRepository(params User[] users) : ThrowingUserRepository
    {
        public override Task<User?> GetByIdAsync(Guid id, CancellationToken ct = default) =>
            Task.FromResult(users.FirstOrDefault(u => u.Id == id));
    }

    /// <summary>Como la anterior, pero además dice cuántos administradores activos hay.</summary>
    private sealed class SingleUserWithAdminCountRepository(User user, int activeAdmins) : ThrowingUserRepository
    {
        public override Task<User?> GetByIdAsync(Guid id, CancellationToken ct = default) =>
            Task.FromResult<User?>(user);

        public override Task<int> CountActiveAdminsAsync(Guid tenantId, CancellationToken ct = default) =>
            Task.FromResult(activeAdmins);
    }

    private static User Admin(Guid tenantId) =>
        User.Register(tenantId, "Tania", "Ruiz", "tania@example.com", "hash", UserActorType.TenantAdmin).Value;

    private static User Owner(Guid tenantId) =>
        User.Register(
            tenantId,
            "Olga",
            "Rey",
            "olga@example.com",
            "hash",
            UserActorType.TenantAdmin,
            onboardingId: Guid.NewGuid()
        ).Value;

    private static User Employee(Guid tenantId) =>
        User.Register(tenantId, "Elio", "Paz", "elio@example.com", "hash", UserActorType.TenantEmployee).Value;

    private static Task<BuildingBlocks.Results.Result> DeactivateAsync(
        Guid tenantId,
        User target,
        UserActorType? callerActorType,
        IUserRepository users
    ) =>
        DeactivateUserHandler.Handle(
            new DeactivateUserCommand(tenantId, target.Id, Guid.NewGuid(), callerActorType),
            users,
            new NoopTenantAdminLock(),
            new SessionAccessCutoff(
                new ThrowingSessionRepository(),
                new ThrowingDenylist(),
                new ThrowingSessionRevocationPublisher()
            ),
            new ThrowingAuthAuditWriter(),
            new ThrowingRequestContext(),
            new ThrowingCorrelationContext(),
            new ThrowingUnitOfWork(),
            new FakeMessageBus(),
            new InMemoryCredentialTokenRepository(),
            PortalAccountsTestKit.Open(),
            NoPlatformOwners.Instance,
            CancellationToken.None
        );

    /// <summary>
    /// <c>users.manage</c> alcanza para dar de baja a un empleado, no a un administrador: un empleado
    /// con el permiso delegado podía desactivar a su propio jefe.
    /// </summary>
    [Theory]
    [InlineData(UserActorType.TenantEmployee)]
    [InlineData(UserActorType.CustomerPortal)]
    [InlineData(null)]
    public async Task DeactivateUserHandler_refuses_a_non_admin_caller_against_an_admin_target(
        UserActorType? callerActorType
    )
    {
        var tenantId = Guid.NewGuid();
        var target = Admin(tenantId);

        var result = await DeactivateAsync(tenantId, target, callerActorType, new SingleUserRepository(target));

        Assert.True(result.IsFailure);
        Assert.Equal("User.Hierarchy", result.Error.Code);
        Assert.True(target.IsActive);
    }

    [Fact]
    public async Task DeactivateUserHandler_refuses_to_leave_the_tenant_without_an_active_admin()
    {
        var tenantId = Guid.NewGuid();
        var target = Admin(tenantId);

        var result = await DeactivateAsync(
            tenantId,
            target,
            UserActorType.TenantAdmin,
            new SingleUserWithAdminCountRepository(target, activeAdmins: 1)
        );

        Assert.True(result.IsFailure);
        Assert.Equal("User.LastAdmin", result.Error.Code);
        Assert.True(target.IsActive);
    }

    [Fact]
    public async Task DeactivateUserHandler_lets_an_employee_caller_deactivate_another_employee()
    {
        // Regresión: la jerarquía nueva no toca el caso normal (dar de baja a un empleado con
        // users.manage sigue funcionando para un empleado).
        var tenantId = Guid.NewGuid();
        var target = Employee(tenantId);

        var result = await DeactivateUserHandler.Handle(
            new DeactivateUserCommand(tenantId, target.Id, Guid.NewGuid(), UserActorType.TenantEmployee),
            new SingleUserRepository(target),
            new NoopTenantAdminLock(),
            new SessionAccessCutoff(
                new QuietSessionRepository(),
                new QuietDenylist(),
                new RecordingSessionRevocationPublisher()
            ),
            new QuietAuthAuditWriter(),
            new QuietRequestContext(),
            new QuietCorrelationContext(),
            new QuietUnitOfWork(),
            new FakeMessageBus(),
            new InMemoryCredentialTokenRepository(),
            PortalAccountsTestKit.Open(),
            NoPlatformOwners.Instance,
            CancellationToken.None
        );

        Assert.True(result.IsSuccess, result.IsFailure ? result.Error.Code : null);
        Assert.False(target.IsActive);
    }

    /// <summary>Dobles silenciosos para el camino feliz: acá el test mira el resultado, no los efectos.</summary>
    private sealed class QuietSessionRepository : ISessionRepository
    {
        public Task<IReadOnlyList<UserSession>> GetActiveSessionsByTenantAsync(
            Guid tenantId,
            CancellationToken ct = default
        ) => Task.FromResult<IReadOnlyList<UserSession>>([]);

        public Task AddSessionAsync(UserSession session, CancellationToken ct = default) => Task.CompletedTask;

        public Task<UserSession?> GetSessionByIdAsync(Guid sessionId, CancellationToken ct = default) =>
            Task.FromResult<UserSession?>(null);

        public Task<IReadOnlyList<UserSession>> GetActiveSessionsByUserAsync(
            Guid userId,
            CancellationToken ct = default
        ) => Task.FromResult<IReadOnlyList<UserSession>>([]);

        public Task AddTokenAsync(RefreshToken token, CancellationToken ct = default) => Task.CompletedTask;

        public Task<RefreshToken?> GetTokenByHashAsync(string tokenHash, CancellationToken ct = default) =>
            Task.FromResult<RefreshToken?>(null);

        public Task<int> RevokeSessionAsync(Guid sessionId, string reason, CancellationToken ct = default) =>
            Task.FromResult(0);

        public Task<int> RevokeSurfaceTokensAsync(
            Guid sessionId,
            SessionSurface surface,
            string reason,
            CancellationToken ct = default
        ) => Task.FromResult(0);

        public Task<bool> HasActiveChainAsync(Guid sessionId, SessionSurface surface, CancellationToken ct = default) =>
            Task.FromResult(false);

        public Task<int> RevokeAllForUserAsync(
            Guid userId,
            string reason,
            Guid? exceptSessionId = null,
            CancellationToken ct = default
        ) => Task.FromResult(0);

        public Task<int> RevokeAllForTenantAsync(Guid tenantId, string reason, CancellationToken ct = default) =>
            Task.FromResult(0);
    }

    /// <summary>A5 — registra los anuncios de revocación para poder afirmar que salieron.</summary>
    private sealed class RecordingSessionRevocationPublisher : ISessionRevocationPublisher
    {
        public List<(Guid TenantId, Guid UserId, Guid SessionId, string Reason)> Published { get; } = [];

        public Task PublishRevokedAsync(
            Guid tenantId,
            Guid userId,
            Guid sessionId,
            string reason,
            CancellationToken ct = default
        )
        {
            Published.Add((tenantId, userId, sessionId, reason));
            return Task.CompletedTask;
        }
    }

    private sealed class QuietDenylist : IAccessTokenDenylist
    {
        public Task DenySessionAsync(Guid sessionId, TimeSpan ttl, CancellationToken ct = default) =>
            Task.CompletedTask;

        public Task<bool> IsSessionDeniedAsync(Guid sessionId, CancellationToken ct = default) =>
            Task.FromResult(false);
    }

    private sealed class QuietAuthAuditWriter : IAuthAuditWriter
    {
        public Task AddAsync(TaxVision.Auth.Domain.Audit.AuthAuditLog log, CancellationToken ct = default) =>
            Task.CompletedTask;
    }

    private sealed class QuietUnitOfWork : BuildingBlocks.Persistence.IUnitOfWork
    {
        public Task<int> SaveChangesAsync(CancellationToken ct = default) => Task.FromResult(1);
    }

    private sealed class QuietRequestContext : IRequestContext
    {
        public string? IpAddress => "203.0.113.10";
        public string? UserAgent => "test-agent";
        public string? ActorType => null;
    }

    private sealed class QuietCorrelationContext : BuildingBlocks.Common.ICorrelationContext
    {
        public string CorrelationId => "test-correlation-id";

        public void Set(string correlationId) { }

        public IDisposable Push(string correlationId) => new NoopScope();

        private sealed class NoopScope : IDisposable
        {
            public void Dispose() { }
        }
    }

    private static SessionAccessCutoff NoCutoff() =>
        new(new ThrowingSessionRepository(), new QuietDenylist(), new RecordingSessionRevocationPublisher());

    [Fact]
    public async Task AssignUserRolesHandler_rejects_self_assignment_before_touching_any_repository()
    {
        var userId = Guid.NewGuid();
        var command = new AssignUserRolesCommand(
            TenantId: Guid.NewGuid(),
            TargetUserId: userId,
            RoleIds: [Guid.NewGuid()],
            AssignedByUserId: userId
        );

        var result = await AssignUserRolesHandler.Handle(
            command,
            new ThrowingUserRepository(),
            new ThrowingRoleRepository(),
            new NoopTenantAdminLock(),
            NoCutoff(),
            new ThrowingAuthAuditWriter(),
            new ThrowingRequestContext(),
            new ThrowingCorrelationContext(),
            new ThrowingUnitOfWork(),
            new FakeMessageBus(),
            NoPlatformOwners.Instance,
            CancellationToken.None
        );

        Assert.True(result.IsFailure);
        Assert.Equal("User.SelfAction", result.Error.Code);
    }

    // SP-16: un co-administrador no le cambia los roles al dueño de la oficina.
    [Fact]
    public async Task AssignUserRolesHandler_rejects_changing_the_office_owner_roles()
    {
        var tenantId = Guid.NewGuid();
        var owner = User.Register(
            tenantId,
            "Ada",
            "Owner",
            "owner@example.com",
            "hash",
            UserActorType.TenantAdmin,
            onboardingId: Guid.NewGuid()
        ).Value;

        var result = await AssignUserRolesHandler.Handle(
            new AssignUserRolesCommand(tenantId, owner.Id, [], Guid.NewGuid()),
            new SingleUserRepository(owner),
            new ThrowingRoleRepository(),
            new NoopTenantAdminLock(),
            NoCutoff(),
            new ThrowingAuthAuditWriter(),
            new ThrowingRequestContext(),
            new ThrowingCorrelationContext(),
            new ThrowingUnitOfWork(),
            new FakeMessageBus(),
            NoPlatformOwners.Instance,
            CancellationToken.None
        );

        Assert.Equal("User.OwnerProtected", result.Error.Code);
    }

    /// <summary>La foto de quien se retira no se queda: se quita y se pide su borrado después de guardar.</summary>
    [Fact]
    public async Task OffboardUserHandler_removes_the_avatar_and_requests_its_deletion_after_saving()
    {
        var tenantId = Guid.NewGuid();
        var target = Employee(tenantId);
        var avatar = AvatarDoubles.GiveConfirmedAvatar(target);
        var bus = new FakeMessageBus();
        var unitOfWork = new OrderedUnitOfWork(bus);
        var runs = new InMemoryOffboardingRunRepository();

        var result = await OffboardUserHandler.Handle(
            new OffboardUserCommand(tenantId, target.Id, Guid.NewGuid(), SuccessorUserId: null),
            new SingleUserRepository(target),
            new NoopTenantAdminLock(),
            new OffboardingHygiene(
                new InMemoryMfaRepository(),
                new InMemoryInvitationRepository(),
                new AuthAuditTrail(new QuietAuthAuditWriter(), new QuietRequestContext(), new QuietCorrelationContext())
            ),
            runs,
            new SessionAccessCutoff(
                new QuietSessionRepository(),
                new QuietDenylist(),
                new RecordingSessionRevocationPublisher()
            ),
            new AuthAuditTrail(new QuietAuthAuditWriter(), new QuietRequestContext(), new QuietCorrelationContext()),
            unitOfWork,
            bus,
            NoPlatformOwners.Instance,
            CancellationToken.None
        );

        Assert.True(result.IsSuccess, result.IsFailure ? result.Error.Code : null);
        Assert.Null(target.AvatarFileId);
        var savedAt = Assert.Single(unitOfWork.PublishedAtSave);
        var afterSave = bus.Published.Skip(savedAt).ToList();
        var deletion = Assert.Single(
            afterSave.OfType<BuildingBlocks.Messaging.CloudStorageIntegrationEvents.FilesDeletionRequestedIntegrationEvent>()
        );
        Assert.Equal(avatar, Assert.Single(deletion.Files).FileId);
        Assert.Equal("user_offboarded", deletion.Reason);
        var profile = Assert.Single(
            afterSave.OfType<BuildingBlocks.Messaging.AuthIntegrationEvents.UserProfileUpdatedIntegrationEvent>()
        );
        Assert.Null(profile.AvatarFileId);
        // Acuse por servicio: la corrida nace con todos los pasos esperados del registro.
        var run = Assert.Single(runs.Runs);
        Assert.Equal(target.Id, run.UserId);
        Assert.Equal(OffboardingParticipants.ExpectedSteps.Count(), run.ExpectedCount);
        Assert.Equal(TaxVision.Auth.Domain.Offboarding.OffboardingRunStatus.InProgress, run.Status);
    }

    [Fact]
    public async Task OffboardUserHandler_without_avatar_publishes_no_avatar_messages()
    {
        var tenantId = Guid.NewGuid();
        var target = Employee(tenantId);
        var bus = new FakeMessageBus();

        await OffboardUserHandler.Handle(
            new OffboardUserCommand(tenantId, target.Id, Guid.NewGuid(), SuccessorUserId: null),
            new SingleUserRepository(target),
            new NoopTenantAdminLock(),
            new OffboardingHygiene(
                new InMemoryMfaRepository(),
                new InMemoryInvitationRepository(),
                new AuthAuditTrail(new QuietAuthAuditWriter(), new QuietRequestContext(), new QuietCorrelationContext())
            ),
            new InMemoryOffboardingRunRepository(),
            new SessionAccessCutoff(
                new QuietSessionRepository(),
                new QuietDenylist(),
                new RecordingSessionRevocationPublisher()
            ),
            new AuthAuditTrail(new QuietAuthAuditWriter(), new QuietRequestContext(), new QuietCorrelationContext()),
            new QuietUnitOfWork(),
            bus,
            NoPlatformOwners.Instance,
            CancellationToken.None
        );

        Assert.DoesNotContain(
            bus.Published,
            message =>
                message is BuildingBlocks.Messaging.CloudStorageIntegrationEvents.FilesDeletionRequestedIntegrationEvent
        );
        Assert.DoesNotContain(
            bus.Published,
            message => message is BuildingBlocks.Messaging.AuthIntegrationEvents.UserProfileUpdatedIntegrationEvent
        );
    }

    /// <summary>
    /// El guard de "último admin" protege a los admins ACTIVOS: retirar a uno ya suspendido no cambia cuántos
    /// quedan, así que no se bloquea aunque solo quede un admin activo.
    /// </summary>
    [Fact]
    public async Task OffboardUserHandler_retires_a_suspended_admin_when_a_single_active_admin_remains()
    {
        var tenantId = Guid.NewGuid();
        var target = Admin(tenantId);
        target.Deactivate(Guid.NewGuid(), DateTime.UtcNow);

        var result = await OffboardAsync(
            tenantId,
            target,
            new SingleUserWithAdminCountRepository(target, activeAdmins: 1),
            new InMemoryMfaRepository(),
            new InMemoryInvitationRepository(),
            new QuietAuthAuditWriter()
        );

        Assert.True(result.IsSuccess, result.IsFailure ? result.Error.Code : null);
        Assert.Equal(UserStatus.Offboarded, target.Status);
    }

    [Fact]
    public async Task OffboardUserHandler_refuses_to_remove_the_last_active_admin()
    {
        var tenantId = Guid.NewGuid();
        var target = Admin(tenantId);

        var result = await OffboardAsync(
            tenantId,
            target,
            new SingleUserWithAdminCountRepository(target, activeAdmins: 1),
            new InMemoryMfaRepository(),
            new InMemoryInvitationRepository(),
            new QuietAuthAuditWriter()
        );

        Assert.True(result.IsFailure);
        Assert.Equal("User.LastAdmin", result.Error.Code);
        Assert.Equal(UserStatus.Active, target.Status);
    }

    [Fact]
    public async Task DeactivateUserHandler_refuses_the_account_owner_and_touches_nothing()
    {
        var tenantId = Guid.NewGuid();
        var owner = Owner(tenantId);
        var bus = new FakeMessageBus();

        // Los dobles Throwing prueban que no se cortan sesiones, ni se audita, ni se guarda.
        var result = await DeactivateUserHandler.Handle(
            new DeactivateUserCommand(tenantId, owner.Id, Guid.NewGuid(), UserActorType.TenantAdmin),
            new SingleUserWithAdminCountRepository(owner, activeAdmins: 2),
            new NoopTenantAdminLock(),
            new SessionAccessCutoff(
                new ThrowingSessionRepository(),
                new ThrowingDenylist(),
                new ThrowingSessionRevocationPublisher()
            ),
            new ThrowingAuthAuditWriter(),
            new ThrowingRequestContext(),
            new ThrowingCorrelationContext(),
            new ThrowingUnitOfWork(),
            bus,
            new InMemoryCredentialTokenRepository(),
            PortalAccountsTestKit.Open(),
            NoPlatformOwners.Instance,
            CancellationToken.None
        );

        Assert.Equal("User.OwnerSlot", result.Error.Code);
        Assert.True(owner.IsActive);
        Assert.Empty(bus.Published);
    }

    [Fact]
    public async Task OffboardUserHandler_refuses_the_account_owner_and_keeps_the_state()
    {
        var tenantId = Guid.NewGuid();
        var owner = Owner(tenantId);

        var result = await OffboardAsync(
            tenantId,
            owner,
            new SingleUserWithAdminCountRepository(owner, activeAdmins: 2),
            new InMemoryMfaRepository(),
            new InMemoryInvitationRepository(),
            new QuietAuthAuditWriter()
        );

        Assert.Equal("User.OwnerSlot", result.Error.Code);
        Assert.Equal(UserStatus.Active, owner.Status);
        Assert.True(owner.IsActive);
    }

    /// <summary>
    /// Higiene al retirar: sin TOTP, recovery codes ni dispositivos de confianza vivos, y sin invitaciones de
    /// staff pendientes a su nombre (llevan roles que él eligió). Las de portal y las de otros no se tocan.
    /// </summary>
    [Fact]
    public async Task OffboardUserHandler_purges_mfa_and_cancels_the_pending_staff_invitations_the_leaver_sent()
    {
        var tenantId = Guid.NewGuid();
        var target = Employee(tenantId);
        var actorId = Guid.NewGuid();
        var mfa = new InMemoryMfaRepository();
        mfa.Enroll(target);
        var invitations = new InMemoryInvitationRepository();
        var sentByLeaver = Invite(tenantId, "new.hire@example.com", UserActorType.TenantEmployee, null, target.Id);
        var portalByLeaver = Invite(
            tenantId,
            "client@example.com",
            UserActorType.CustomerPortal,
            Guid.NewGuid(),
            target.Id
        );
        var sentByOther = Invite(tenantId, "other@example.com", UserActorType.TenantEmployee, null, Guid.NewGuid());
        invitations.Invitations.AddRange([sentByLeaver, portalByLeaver, sentByOther]);
        var audit = new FakeAuthAuditWriter();

        var result = await OffboardAsync(
            tenantId,
            target,
            new SingleUserRepository(target),
            mfa,
            invitations,
            audit,
            actorId
        );

        Assert.True(result.IsSuccess, result.IsFailure ? result.Error.Code : null);
        Assert.False(target.MfaEnabled);
        Assert.Empty(mfa.Methods);
        Assert.Empty(mfa.Codes);
        Assert.All(mfa.Devices, device => Assert.False(device.IsActive));

        Assert.Equal(InvitationStatus.Cancelled, sentByLeaver.Status);
        Assert.Equal(actorId, sentByLeaver.CancelledByUserId);
        Assert.Equal(InvitationStatus.Pending, portalByLeaver.Status);
        Assert.Equal(InvitationStatus.Pending, sentByOther.Status);

        var cancelledLog = Assert.Single(audit.Logs, log => log.Action == AuthAuditAction.InvitationCancelled);
        Assert.Equal(sentByLeaver.Id, cancelledLog.TargetId);
        var offboardedLog = Assert.Single(audit.Logs, log => log.Action == AuthAuditAction.UserOffboarded);
        Assert.Contains("\"cancelledInvitations\":1", offboardedLog.DetailsJson);
    }

    [Fact]
    public async Task OffboardUserHandler_keeps_the_offboarding_record_with_actor_successor_and_reason()
    {
        var tenantId = Guid.NewGuid();
        var target = Employee(tenantId);
        var successor = Employee(tenantId);
        var actor = Guid.NewGuid();
        var runs = new InMemoryOffboardingRunRepository();

        var result = await OffboardUserHandler.Handle(
            new OffboardUserCommand(tenantId, target.Id, actor, successor.Id, OffboardingReason.Resigned, " New job "),
            new UsersByIdRepository(target, successor),
            new NoopTenantAdminLock(),
            new OffboardingHygiene(
                new InMemoryMfaRepository(),
                new InMemoryInvitationRepository(),
                new AuthAuditTrail(new QuietAuthAuditWriter(), new QuietRequestContext(), new QuietCorrelationContext())
            ),
            runs,
            new SessionAccessCutoff(
                new QuietSessionRepository(),
                new QuietDenylist(),
                new RecordingSessionRevocationPublisher()
            ),
            new AuthAuditTrail(new QuietAuthAuditWriter(), new QuietRequestContext(), new QuietCorrelationContext()),
            new QuietUnitOfWork(),
            new FakeMessageBus(),
            NoPlatformOwners.Instance,
            CancellationToken.None
        );

        Assert.True(result.IsSuccess);
        var run = Assert.Single(runs.Runs);
        Assert.Equal(actor, run.OffboardedByUserId);
        Assert.Equal(successor.Id, run.SuccessorUserId);
        Assert.Equal(OffboardingReason.Resigned, run.Reason);
        Assert.Equal("New job", run.ReasonNote);
    }

    [Fact]
    public async Task OffboardUserHandler_rejects_a_bad_note_before_touching_the_user()
    {
        var tenantId = Guid.NewGuid();
        var target = Employee(tenantId);

        var result = await OffboardUserHandler.Handle(
            new OffboardUserCommand(
                tenantId,
                target.Id,
                Guid.NewGuid(),
                null,
                OffboardingReason.Other,
                new string('a', OffboardingDetails.ReasonNoteMaxLength + 1)
            ),
            new UsersByIdRepository(target),
            new NoopTenantAdminLock(),
            new OffboardingHygiene(
                new InMemoryMfaRepository(),
                new InMemoryInvitationRepository(),
                new AuthAuditTrail(new QuietAuthAuditWriter(), new QuietRequestContext(), new QuietCorrelationContext())
            ),
            new InMemoryOffboardingRunRepository(),
            new SessionAccessCutoff(
                new QuietSessionRepository(),
                new QuietDenylist(),
                new RecordingSessionRevocationPublisher()
            ),
            new AuthAuditTrail(new QuietAuthAuditWriter(), new QuietRequestContext(), new QuietCorrelationContext()),
            new QuietUnitOfWork(),
            new FakeMessageBus(),
            NoPlatformOwners.Instance,
            CancellationToken.None
        );

        Assert.Equal("Offboarding.ReasonNoteTooLong", result.Error.Code);
        Assert.NotEqual(UserStatus.Offboarded, target.Status);
    }

    private static Task<BuildingBlocks.Results.Result> OffboardAsync(
        Guid tenantId,
        User target,
        IUserRepository users,
        IMfaRepository mfa,
        IInvitationRepository invitations,
        IAuthAuditWriter audit,
        Guid? actorId = null
    ) =>
        OffboardUserHandler.Handle(
            new OffboardUserCommand(tenantId, target.Id, actorId ?? Guid.NewGuid(), SuccessorUserId: null),
            users,
            new NoopTenantAdminLock(),
            new OffboardingHygiene(
                mfa,
                invitations,
                new AuthAuditTrail(audit, new QuietRequestContext(), new QuietCorrelationContext())
            ),
            new InMemoryOffboardingRunRepository(),
            new SessionAccessCutoff(
                new QuietSessionRepository(),
                new QuietDenylist(),
                new RecordingSessionRevocationPublisher()
            ),
            new AuthAuditTrail(audit, new QuietRequestContext(), new QuietCorrelationContext()),
            new QuietUnitOfWork(),
            new FakeMessageBus(),
            NoPlatformOwners.Instance,
            CancellationToken.None
        );

    private static Invitation Invite(
        Guid tenantId,
        string email,
        UserActorType actorType,
        Guid? customerId,
        Guid invitedByUserId
    ) =>
        Invitation
            .Create(
                tenantId,
                email,
                actorType,
                customerId,
                invitedByUserId,
                Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(Guid.NewGuid().ToByteArray())),
                DateTime.UtcNow.AddDays(7)
            )
            .Value;

    /// <summary>El evento de perfil es el perfil completo: un cambio de nombre lleva también la foto actual.</summary>
    [Fact]
    public async Task UpdateMyProfileHandler_name_change_event_carries_the_current_avatar()
    {
        var user = Employee(Guid.NewGuid());
        var avatar = AvatarDoubles.GiveConfirmedAvatar(user);
        var bus = new FakeMessageBus();

        var result = await UpdateMyProfileHandler.Handle(
            new UpdateMyProfileCommand(user.Id, "Eliot", "Paz", null),
            new SingleUserRepository(user),
            new QuietAuthAuditWriter(),
            new QuietRequestContext(),
            new QuietCorrelationContext(),
            new QuietUnitOfWork(),
            bus,
            CancellationToken.None
        );

        Assert.True(result.IsSuccess);
        var profile = Assert.IsType<BuildingBlocks.Messaging.AuthIntegrationEvents.UserProfileUpdatedIntegrationEvent>(
            Assert.Single(bus.Published)
        );
        Assert.Equal("Eliot", profile.Name);
        Assert.Equal(avatar, profile.AvatarFileId);
    }
}
