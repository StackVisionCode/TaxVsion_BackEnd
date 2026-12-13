using System.Text.Json;
using BuildingBlocks.Common;
using BuildingBlocks.Messaging.AuthIntegrationEvents;
using BuildingBlocks.Persistence;
using BuildingBlocks.Results;
using BuildingBlocks.Tenancy;
using TaxVision.Auth.Application.Abstractions;
using TaxVision.Auth.Application.Invitations.Commands;
using TaxVision.Auth.Application.Users;
using TaxVision.Auth.Domain.Audit;
using TaxVision.Auth.Domain.Invitations;
using TaxVision.Auth.Domain.Roles;
using TaxVision.Auth.Domain.Tenants;
using TaxVision.Auth.Domain.Users;

namespace TaxVision.Auth.Tests.Application;

/// <summary>
/// Cubre el gap de producción encontrado el 2026-07-24: un usuario dado de alta por invitación
/// nunca bumpeaba <see cref="User.PermissionsVersion"/> ni publicaba
/// <see cref="UserRolesChangedIntegrationEvent"/>, así que quedaba sin fila de proyección de
/// permisos en ningún servicio para siempre — RBAC Fase 7/7.5 lo rechaza en frío. Ver
/// AcceptInvitation.cs para el fix real; este test prueba que el side-effect ocurre de verdad,
/// no solo que compila.
/// </summary>
public sealed class AcceptInvitationHandlerTests
{
    private const string RawToken = "raw-invitation-token";
    private const string FixedTokenHash = "aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa";

    private sealed class FakeInvitationRepository(Invitation invitation) : IInvitationRepository
    {
        public Task<IReadOnlyList<Invitation>> ListPendingStaffSentByAsync(
            Guid tenantId,
            Guid invitedByUserId,
            CancellationToken ct = default
        ) => Task.FromResult<IReadOnlyList<Invitation>>([]);

        public Task<Invitation?> GetByIdAsync(Guid invitationId, CancellationToken ct = default) =>
            throw new NotSupportedException();

        public Task<Invitation?> GetByTokenHashAsync(string tokenHash, CancellationToken ct = default) =>
            Task.FromResult<Invitation?>(invitation);

        public Task<bool> HasPendingAsync(
            Guid tenantId,
            string email,
            UserAccountKind kind,
            CancellationToken ct = default
        ) => throw new NotSupportedException();

        public Task<Invitation?> GetPendingAsync(
            Guid tenantId,
            string email,
            UserAccountKind kind,
            CancellationToken ct = default
        ) => throw new NotSupportedException();

        public Task AddAsync(Invitation invitation, CancellationToken ct = default) =>
            throw new NotSupportedException();

        public Task<int> CountPendingAsync(Guid tenantId, CancellationToken ct = default) =>
            throw new NotSupportedException();

        public Task<(IReadOnlyList<Invitation> Items, int TotalCount)> GetPagedAsync(
            Guid tenantId,
            InvitationStatus? status,
            int page,
            int size,
            Guid? customerId = null,
            CancellationToken ct = default
        ) => throw new NotSupportedException();
    }

    private sealed class FakeInvitationTokenService : IInvitationTokenService
    {
        public InvitationToken Generate() => throw new NotSupportedException();

        public string Hash(string rawToken) => FixedTokenHash;
    }

    private sealed class FakeLoginThrottler : ILoginThrottler
    {
        public TimeSpan? InvitationAcceptRetryAfter { get; init; }

        public Task<TimeSpan?> GetIpRetryAfterAsync(string? ipAddress, CancellationToken ct = default) =>
            Task.FromResult<TimeSpan?>(null);

        public Task RegisterFailureAsync(string? ipAddress, CancellationToken ct = default) => Task.CompletedTask;

        public Task<TimeSpan?> GetEmailRetryAfterAsync(
            string email,
            TaxVision.Auth.Domain.Users.UserAccountKind? accountKind,
            CancellationToken ct = default
        ) => Task.FromResult<TimeSpan?>(null);

        public Task RegisterEmailFailureAsync(
            string email,
            TaxVision.Auth.Domain.Users.UserAccountKind? accountKind,
            CancellationToken ct = default
        ) => Task.CompletedTask;

        public Task ResetEmailFailuresAsync(
            string email,
            TaxVision.Auth.Domain.Users.UserAccountKind? accountKind,
            CancellationToken ct = default
        ) => Task.CompletedTask;

        public Task<bool> IsOtpResendThrottledAsync(Guid userId, CancellationToken ct = default) =>
            Task.FromResult(false);

        public Task RegisterOtpSentAsync(Guid userId, CancellationToken ct = default) => Task.CompletedTask;

        public Task<TimeSpan?> GetPasswordResetRetryAfterAsync(
            string email,
            string? ipAddress,
            CancellationToken ct = default
        ) => Task.FromResult<TimeSpan?>(null);

        public Task RegisterPasswordResetRequestAsync(
            string email,
            string? ipAddress,
            CancellationToken ct = default
        ) => Task.CompletedTask;

        public Task<TimeSpan?> GetInvitationAcceptRetryAfterAsync(string? ipAddress, CancellationToken ct = default) =>
            Task.FromResult(InvitationAcceptRetryAfter);

        public Task RegisterInvitationAcceptAttemptAsync(string? ipAddress, CancellationToken ct = default) =>
            Task.CompletedTask;

        public Task<Result> AuthorizeOnboardingChallengeCreationAsync(
            string email,
            string ipAddress,
            CancellationToken ct = default
        ) => Task.FromResult(Result.Success());

        public Task<Result> AuthorizeOnboardingResendAsync(Guid challengeId, CancellationToken ct = default) =>
            Task.FromResult(Result.Success());
    }

    private sealed class FakeUserRepository : IUserRepository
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

        public Task<int> CountActiveAdminsAsync(Guid tenantId, CancellationToken ct = default) =>
            throw new NotSupportedException();

        public User? Added { get; private set; }

        public Task<User?> GetByIdAsync(Guid id, CancellationToken ct = default) =>
            Task.FromResult(Added?.Id == id ? Added : null);

        public Task<User?> GetByEmailAsync(
            Guid tenantId,
            string email,
            UserAccountKind kind,
            CancellationToken ct = default
        ) => throw new NotSupportedException();

        public Task<bool> EmailExistsAsync(
            Guid tenantId,
            string email,
            UserAccountKind kind,
            CancellationToken ct = default
        ) => Task.FromResult(false);

        public Task<User?> GetPortalUserByCustomerAsync(
            Guid tenantId,
            Guid customerId,
            CancellationToken ct = default
        ) => throw new NotSupportedException();

        public Task<User?> GetByOnboardingIdAsync(Guid onboardingId, CancellationToken ct = default) =>
            Task.FromResult<User?>(null);

        public Task<IReadOnlyList<Guid>> GetActiveTenantIdsByEmailAsync(
            string email,
            UserAccountKind kind,
            CancellationToken ct = default
        ) => throw new NotSupportedException();

        public Task AddAsync(User user, CancellationToken ct = default)
        {
            Added = user;
            return Task.CompletedTask;
        }

        public Task<int> CountActiveAsync(Guid tenantId, CancellationToken ct = default) =>
            throw new NotSupportedException();

        public Task<User?> GetPrimaryAdminAsync(Guid tenantId, CancellationToken ct = default) =>
            throw new NotSupportedException();

        public Task<(IReadOnlyList<User> Items, int TotalCount)> GetPagedAsync(
            Guid tenantId,
            int page,
            int size,
            string? search,
            bool? isActive,
            Guid? customerId = null,
            UserAccountKind? accountKind = null,
            CancellationToken ct = default
        ) => throw new NotSupportedException();
    }

    private sealed class FakeTenantRegistry(Tenant tenant) : ITenantRegistry
    {
        public Task<Tenant?> GetByIdAsync(Guid tenantId, CancellationToken ct = default) =>
            Task.FromResult<Tenant?>(tenant);

        public Task UpsertCreatedAsync(
            Guid tenantId,
            string name,
            string subDomain,
            TenantKind kind,
            string defaultTimeZoneId,
            CancellationToken ct = default
        ) => throw new NotSupportedException();

        public Task SetActiveAsync(Guid tenantId, bool isActive, CancellationToken ct = default) =>
            throw new NotSupportedException();

        public Task SetBillingBlockedAsync(
            Guid tenantId,
            bool blocked,
            string? reason,
            CancellationToken ct = default
        ) => throw new NotSupportedException();
    }

    private sealed class FakePasswordHasher : IPasswordHasher
    {
        public bool NeedsRehash(string hash) => false;

        public string Hash(string password) => $"hashed:{password}";

        public bool Verify(string password, string hash) => hash == $"hashed:{password}";
    }

    private sealed class FakeRoleRepository : IRoleRepository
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

        private readonly List<Role> _roles = [];
        public IReadOnlyList<Permission> Catalog { get; init; } = [];

        public void Seed(Role role) => _roles.Add(role);

        public Task<Role?> GetByIdAsync(Guid roleId, CancellationToken ct = default) =>
            Task.FromResult(_roles.SingleOrDefault(r => r.Id == roleId));

        public Task<IReadOnlyList<Role>> GetByTenantAsync(Guid tenantId, CancellationToken ct = default) =>
            throw new NotSupportedException();

        public Task<IReadOnlyList<Role>> GetByIdsAsync(
            Guid tenantId,
            IReadOnlyCollection<Guid> roleIds,
            CancellationToken ct = default
        ) => Task.FromResult<IReadOnlyList<Role>>(_roles.Where(r => roleIds.Contains(r.Id)).ToList());

        public Task AddAsync(Role role, CancellationToken ct = default) => throw new NotSupportedException();

        public Task<bool> NameExistsAsync(Guid tenantId, string name, CancellationToken ct = default) =>
            throw new NotSupportedException();

        public Task<int> CountUsersInRoleAsync(Guid roleId, CancellationToken ct = default) =>
            throw new NotSupportedException();

        public Task<IReadOnlyList<Permission>> GetPermissionsCatalogAsync(CancellationToken ct = default) =>
            Task.FromResult(Catalog);

        public Task<IReadOnlyList<Role>> GetUserRolesAsync(Guid userId, CancellationToken ct = default) =>
            throw new NotSupportedException();

        public Task<IReadOnlyList<string>> GetEffectivePermissionCodesAsync(
            Guid userId,
            CancellationToken ct = default
        ) => throw new NotSupportedException();

        public IReadOnlyList<Guid>? AppliedRoleIds { get; private set; }

        public Task ReplaceUserRolesAsync(
            Guid userId,
            IReadOnlyCollection<Guid> roleIds,
            Guid? assignedByUserId,
            CancellationToken ct = default
        )
        {
            AppliedRoleIds = roleIds.ToList();
            return Task.CompletedTask;
        }

        public Task EnsureSystemRolesAsync(Guid tenantId, CancellationToken ct = default) =>
            throw new NotSupportedException();

        public Task EnsureSystemRolesCommittedAsync(Guid tenantId, CancellationToken ct = default) =>
            EnsureSystemRolesAsync(tenantId, ct);

        public Task<IReadOnlyList<Guid>> GetDeniedPermissionIdsAsync(Guid userId, CancellationToken ct = default) =>
            Task.FromResult<IReadOnlyList<Guid>>([]);

        public Task ReplaceUserDeniesAsync(
            Guid userId,
            IReadOnlyCollection<PermissionDenyInput> denies,
            Guid? deniedByUserId,
            CancellationToken ct = default
        )
        {
            AppliedDenies = denies.Select(deny => deny.PermissionId).ToList();
            return Task.CompletedTask;
        }

        public IReadOnlyList<Guid> AppliedDenies { get; private set; } = [];

        public Task<Role?> GetSystemRoleAsync(Guid tenantId, string systemRoleName, CancellationToken ct = default) =>
            Task.FromResult(_roles.SingleOrDefault(r => r.TenantId == tenantId && r.Name == systemRoleName));
    }

    private sealed class FakeAuthAuditWriter : IAuthAuditWriter
    {
        public Task AddAsync(AuthAuditLog log, CancellationToken ct = default) => Task.CompletedTask;
    }

    private sealed class FakeRequestContext : IRequestContext
    {
        public string? IpAddress => null;
        public string? UserAgent => null;
        public string? ActorType => null;
    }

    private sealed class FakeUnitOfWork : IUnitOfWork
    {
        public Task<int> SaveChangesAsync(CancellationToken ct = default) => Task.FromResult(0);
    }

    private sealed class FakeCorrelationContext : ICorrelationContext
    {
        public string CorrelationId => "test-correlation-id";

        public void Set(string correlationId) { }

        public IDisposable Push(string correlationId) => NullDisposable.Instance;

        private sealed class NullDisposable : IDisposable
        {
            public static readonly NullDisposable Instance = new();

            public void Dispose() { }
        }
    }

    private static Permission StaffPermission() =>
        Permission.Seed(Guid.NewGuid(), "customers.view", "customers", "desc", isCustomerPortal: false);

    [Fact]
    public async Task AcceptInvitation_with_roles_bumps_version_and_publishes_UserRolesChanged()
    {
        var tenantId = Guid.NewGuid();
        var tenant = Tenant.Register(tenantId, "Acme", "acme", TenantKind.Customer, "America/Santo_Domingo").Value;

        var permission = StaffPermission();
        var role = Role.Create(tenantId, "Staff", null).Value;
        Assert.True(role.SetPermissions([permission.Id]).IsSuccess);

        var invitation = Invitation
            .Create(
                tenantId,
                "newhire@example.com",
                UserActorType.TenantEmployee,
                customerId: null,
                invitedByUserId: Guid.NewGuid(),
                tokenHash: FixedTokenHash,
                expiresAtUtc: DateTime.UtcNow.AddDays(1),
                roleIdsJson: JsonSerializer.Serialize(new[] { role.Id })
            )
            .Value;

        var users = new FakeUserRepository();
        var roles = new FakeRoleRepository { Catalog = [permission] };
        roles.Seed(role);
        var bus = new FakeMessageBus();

        var command = new AcceptInvitationCommand(
            InvitationToken: RawToken,
            Name: "Ana",
            LastName: "Gomez",
            Password: "Str0ng-Passw0rd!"
        );

        var result = await AcceptInvitationHandler.Handle(
            command,
            new FakeInvitationRepository(invitation),
            new FakeInvitationTokenService(),
            users,
            new FakeTenantRegistry(tenant),
            new FakePasswordHasher(),
            roles,
            new FakeLoginThrottler(),
            new FakeAuthAuditWriter(),
            new FakeRequestContext(),
            new FakeUnitOfWork(),
            bus,
            new FakeCorrelationContext(),
            ApplicationAccessTestKit.Gate(),
            PortalAccountsTestKit.Open(),
            Microsoft.Extensions.Options.Options.Create(
                new BuildingBlocks.Messaging.PlatformIntegrationEvents.PlatformAuditOptions()
            ),
            new FixedBreachCheck(false),
            CancellationToken.None
        );

        Assert.True(result.IsSuccess, result.IsFailure ? result.Error.Message : null);

        // El bug real: sin el fix, esto quedaba en 0 para siempre y el usuario nunca aparecía
        // en ninguna UserPermissionsProjection — ProjectionPermissionsSource lo rechazaba en frío.
        Assert.NotNull(users.Added);
        Assert.Equal(1, users.Added!.PermissionsVersion);
        Assert.NotNull(users.Added.PermissionsBackfilledAt);

        var rolesChanged = Assert.Single(bus.Published.OfType<UserRolesChangedIntegrationEvent>());
        Assert.Equal(users.Added.Id, rolesChanged.UserId);
        Assert.Equal(tenantId, rolesChanged.TenantId);
        Assert.Equal(1, rolesChanged.PermissionsVersion);
        Assert.Contains(role.Id, rolesChanged.RoleIds);
        Assert.Contains(permission.Code, rolesChanged.PermissionCodes);

        // El evento de alta ya existía antes del fix — confirma que no lo rompimos.
        Assert.Single(bus.Published.OfType<UserRegisteredIntegrationEvent>());
    }

    // V2-F1-L10: el operador que acepta deja su registro de auditoría de plataforma, sin el token.
    [Fact]
    public async Task Operator_acceptance_records_operator_audit()
    {
        var tenant = Tenant
            .Register(PlatformTenant.Id, "Platform", "platform", TenantKind.Platform, "America/New_York")
            .Value;
        var permission = Permission.Seed(
            Guid.NewGuid(),
            "platform.config.read",
            "platform",
            "desc",
            isCustomerPortal: false,
            isAssignableByTenant: false,
            platformOnly: true
        );
        var role = Role.Create(PlatformTenant.Id, "Support", null, targetActorType: UserActorType.PlatformAdmin).Value;
        Assert.True(role.SetPermissions([permission.Id]).IsSuccess);
        var invitation = Invitation
            .Create(
                PlatformTenant.Id,
                "carlos@example.com",
                UserActorType.PlatformAdmin,
                customerId: null,
                invitedByUserId: Guid.NewGuid(),
                tokenHash: FixedTokenHash,
                expiresAtUtc: DateTime.UtcNow.AddDays(1),
                roleIdsJson: JsonSerializer.Serialize(new[] { role.Id })
            )
            .Value;
        var users = new FakeUserRepository();
        var roles = new FakeRoleRepository { Catalog = [permission] };
        roles.Seed(role);
        var bus = new FakeMessageBus();

        var result = await AcceptInvitationHandler.Handle(
            new AcceptInvitationCommand(RawToken, "Carlos", "Diaz", "Str0ng-Passw0rd!"),
            new FakeInvitationRepository(invitation),
            new FakeInvitationTokenService(),
            users,
            new FakeTenantRegistry(tenant),
            new FakePasswordHasher(),
            roles,
            new FakeLoginThrottler(),
            new FakeAuthAuditWriter(),
            new FakeRequestContext(),
            new FakeUnitOfWork(),
            bus,
            new FakeCorrelationContext(),
            ApplicationAccessTestKit.Gate(),
            PortalAccountsTestKit.Open(),
            Microsoft.Extensions.Options.Options.Create(
                new BuildingBlocks.Messaging.PlatformIntegrationEvents.PlatformAuditOptions { Enabled = true }
            ),
            new FixedBreachCheck(false),
            CancellationToken.None
        );

        Assert.True(result.IsSuccess, result.IsFailure ? result.Error.Message : null);
        Assert.Equal([role.Id], roles.AppliedRoleIds);
        var audit = Assert.Single(
            bus.Published.OfType<BuildingBlocks.Messaging.PlatformIntegrationEvents.PlatformOperatorActionRecordedIntegrationEvent>()
        );
        Assert.Equal(
            TaxVision.Auth.Application.Operators.Commands.OperatorInvitationHandlers.AcceptedAction,
            audit.Action
        );
        Assert.Equal(users.Added!.Id, audit.OperatorUserId);
        Assert.Equal(invitation.Id.ToString(), audit.ResourceId);
        Assert.DoesNotContain(RawToken, JsonSerializer.Serialize(audit));
    }

    /// <summary>
    /// Los roles de la invitación se revalidan al aceptarla, no se aplican tal cual: entre invitar y
    /// aceptar el rol pudo desactivarse. Sin esto el usuario nacía con un rol muerto y sin ninguno
    /// vivo, así que quedaba sin permisos y sin forma de recuperarlos salvo asignación manual.
    /// </summary>
    [Fact]
    public async Task AcceptInvitation_falls_back_to_the_system_role_when_the_invited_role_was_deactivated()
    {
        var tenantId = Guid.NewGuid();
        var tenant = Tenant.Register(tenantId, "Acme", "acme", TenantKind.Customer, "America/Santo_Domingo").Value;

        var permission = StaffPermission();
        var invitedRole = Role.Create(tenantId, "Staff", null).Value;
        Assert.True(invitedRole.SetPermissions([permission.Id]).IsSuccess);
        Assert.True(invitedRole.Deactivate().IsSuccess);

        var systemRole = Role.Create(tenantId, Role.SystemEmployee, null, isSystem: true).Value;
        Assert.True(systemRole.SetPermissions([permission.Id], seeding: true).IsSuccess);

        var invitation = Invitation
            .Create(
                tenantId,
                "newhire@example.com",
                UserActorType.TenantEmployee,
                customerId: null,
                invitedByUserId: Guid.NewGuid(),
                tokenHash: FixedTokenHash,
                expiresAtUtc: DateTime.UtcNow.AddDays(1),
                roleIdsJson: JsonSerializer.Serialize(new[] { invitedRole.Id })
            )
            .Value;

        var roles = new FakeRoleRepository { Catalog = [permission] };
        roles.Seed(invitedRole);
        roles.Seed(systemRole);

        var result = await AcceptInvitationHandler.Handle(
            new AcceptInvitationCommand(RawToken, "Ana", "Gomez", "Str0ng-Passw0rd!"),
            new FakeInvitationRepository(invitation),
            new FakeInvitationTokenService(),
            new FakeUserRepository(),
            new FakeTenantRegistry(tenant),
            new FakePasswordHasher(),
            roles,
            new FakeLoginThrottler(),
            new FakeAuthAuditWriter(),
            new FakeRequestContext(),
            new FakeUnitOfWork(),
            new FakeMessageBus(),
            new FakeCorrelationContext(),
            ApplicationAccessTestKit.Gate(),
            PortalAccountsTestKit.Open(),
            Microsoft.Extensions.Options.Options.Create(
                new BuildingBlocks.Messaging.PlatformIntegrationEvents.PlatformAuditOptions()
            ),
            new FixedBreachCheck(false),
            CancellationToken.None
        );

        Assert.True(result.IsSuccess, result.IsFailure ? result.Error.Message : null);
        Assert.Equal([systemRole.Id], roles.AppliedRoleIds);
    }

    /// <summary>
    /// Un rol de portal no se le aplica a un empleado ni al revés: el actor type de la invitación
    /// manda, aunque la invitación pida ese rol.
    /// </summary>
    [Fact]
    public async Task AcceptInvitation_drops_an_invited_role_that_does_not_fit_the_actor_type()
    {
        var tenantId = Guid.NewGuid();
        var tenant = Tenant.Register(tenantId, "Acme", "acme", TenantKind.Customer, "America/Santo_Domingo").Value;

        var portalPermission = Permission.Seed(
            Guid.NewGuid(),
            "portal.folders.view",
            "documents",
            "desc",
            isCustomerPortal: true
        );
        var staffPermission = StaffPermission();
        var portalRole = Role.Create(tenantId, "Portal", null).Value;
        Assert.True(portalRole.SetPermissions([portalPermission.Id]).IsSuccess);

        var systemRole = Role.Create(tenantId, Role.SystemEmployee, null, isSystem: true).Value;
        Assert.True(systemRole.SetPermissions([staffPermission.Id], seeding: true).IsSuccess);

        var invitation = Invitation
            .Create(
                tenantId,
                "newhire@example.com",
                UserActorType.TenantEmployee,
                customerId: null,
                invitedByUserId: Guid.NewGuid(),
                tokenHash: FixedTokenHash,
                expiresAtUtc: DateTime.UtcNow.AddDays(1),
                roleIdsJson: JsonSerializer.Serialize(new[] { portalRole.Id })
            )
            .Value;

        var roles = new FakeRoleRepository { Catalog = [portalPermission, staffPermission] };
        roles.Seed(portalRole);
        roles.Seed(systemRole);

        var result = await AcceptInvitationHandler.Handle(
            new AcceptInvitationCommand(RawToken, "Ana", "Gomez", "Str0ng-Passw0rd!"),
            new FakeInvitationRepository(invitation),
            new FakeInvitationTokenService(),
            new FakeUserRepository(),
            new FakeTenantRegistry(tenant),
            new FakePasswordHasher(),
            roles,
            new FakeLoginThrottler(),
            new FakeAuthAuditWriter(),
            new FakeRequestContext(),
            new FakeUnitOfWork(),
            new FakeMessageBus(),
            new FakeCorrelationContext(),
            ApplicationAccessTestKit.Gate(),
            PortalAccountsTestKit.Open(),
            Microsoft.Extensions.Options.Options.Create(
                new BuildingBlocks.Messaging.PlatformIntegrationEvents.PlatformAuditOptions()
            ),
            new FixedBreachCheck(false),
            CancellationToken.None
        );

        Assert.True(result.IsSuccess, result.IsFailure ? result.Error.Message : null);
        Assert.Equal([systemRole.Id], roles.AppliedRoleIds);
    }

    [Fact]
    public async Task AcceptInvitation_throttled_by_ip_returns_its_own_error_not_invalid_invitation()
    {
        // Con "invalid or expired" una oficina entera detrás de una IP veía su link válido rechazado sin
        // saber que solo tenía que esperar; el código propio se mapea a 429.
        var tenantId = Guid.NewGuid();
        var invitation = Invitation
            .Create(
                tenantId,
                "newhire@example.com",
                UserActorType.TenantEmployee,
                customerId: null,
                invitedByUserId: Guid.NewGuid(),
                tokenHash: FixedTokenHash,
                expiresAtUtc: DateTime.UtcNow.AddDays(1)
            )
            .Value;
        var users = new FakeUserRepository();

        var result = await AcceptInvitationHandler.Handle(
            new AcceptInvitationCommand(RawToken, "Ana", "Gomez", "Str0ng-Passw0rd!"),
            new FakeInvitationRepository(invitation),
            new FakeInvitationTokenService(),
            users,
            new FakeTenantRegistry(
                Tenant.Register(tenantId, "Acme", "acme", TenantKind.Customer, "America/Santo_Domingo").Value
            ),
            new FakePasswordHasher(),
            new FakeRoleRepository(),
            new FakeLoginThrottler { InvitationAcceptRetryAfter = TimeSpan.FromMinutes(5) },
            new FakeAuthAuditWriter(),
            new FakeRequestContext(),
            new FakeUnitOfWork(),
            new FakeMessageBus(),
            new FakeCorrelationContext(),
            ApplicationAccessTestKit.Gate(),
            PortalAccountsTestKit.Open(),
            Microsoft.Extensions.Options.Options.Create(
                new BuildingBlocks.Messaging.PlatformIntegrationEvents.PlatformAuditOptions()
            ),
            new FixedBreachCheck(false),
            CancellationToken.None
        );

        Assert.True(result.IsFailure);
        Assert.Equal("Auth.InvitationAcceptThrottled", result.Error.Code);
        Assert.Null(users.Added);
    }

    // Un enlace ya usado no devuelve los datos de la cuenta a quien no sabe la contraseña elegida.
    [Theory]
    [InlineData("Str0ng-Passw0rd!", true)]
    [InlineData("Other-Passw0rd!", false)]
    public async Task An_accepted_link_shows_the_account_only_with_the_chosen_password(string password, bool shown)
    {
        var tenantId = Guid.NewGuid();
        var invitation = Invitation
            .Create(
                tenantId,
                "newhire@example.com",
                UserActorType.TenantEmployee,
                customerId: null,
                invitedByUserId: Guid.NewGuid(),
                tokenHash: FixedTokenHash,
                expiresAtUtc: DateTime.UtcNow.AddDays(1)
            )
            .Value;
        var users = new FakeUserRepository();
        Task<BuildingBlocks.Results.Result<UserResponse>> AcceptAsync(string withPassword) =>
            AcceptInvitationHandler.Handle(
                new AcceptInvitationCommand(RawToken, "Ana", "Gomez", withPassword),
                new FakeInvitationRepository(invitation),
                new FakeInvitationTokenService(),
                users,
                new FakeTenantRegistry(
                    Tenant.Register(tenantId, "Acme", "acme", TenantKind.Customer, "America/Santo_Domingo").Value
                ),
                new FakePasswordHasher(),
                new FakeRoleRepository(),
                new FakeLoginThrottler(),
                new FakeAuthAuditWriter(),
                new FakeRequestContext(),
                new FakeUnitOfWork(),
                new FakeMessageBus(),
                new FakeCorrelationContext(),
                ApplicationAccessTestKit.Gate(),
                PortalAccountsTestKit.Open(),
                Microsoft.Extensions.Options.Options.Create(
                    new BuildingBlocks.Messaging.PlatformIntegrationEvents.PlatformAuditOptions()
                ),
                new FixedBreachCheck(false),
                CancellationToken.None
            );
        Assert.True((await AcceptAsync("Str0ng-Passw0rd!")).IsSuccess);

        var again = await AcceptAsync(password);

        Assert.Equal(shown, again.IsSuccess);
    }

    // DV2-12: el rol de plataforma pasa el techo al aceptar; antes se descartaba en silencio.
    [Fact]
    public async Task Operator_keeps_platform_role_on_acceptance()
    {
        var platform = Tenant.Register(PlatformTenant.Id, "Platform", "platform", TenantKind.Platform, "UTC").Value;
        var platformPermission = Permission.Seed(
            Guid.NewGuid(),
            "platform.config.read",
            "platform",
            "desc",
            isCustomerPortal: false,
            isAssignableByTenant: false,
            platformOnly: true
        );
        var role = Role.Create(PlatformTenant.Id, "Support", null, targetActorType: UserActorType.PlatformAdmin).Value;
        Assert.True(role.SetPermissions([platformPermission.Id]).IsSuccess);

        var invitation = Invitation
            .Create(
                PlatformTenant.Id,
                "operator@example.com",
                UserActorType.PlatformAdmin,
                customerId: null,
                invitedByUserId: Guid.NewGuid(),
                tokenHash: FixedTokenHash,
                expiresAtUtc: DateTime.UtcNow.AddDays(1),
                roleIdsJson: JsonSerializer.Serialize(new[] { role.Id })
            )
            .Value;

        var roles = new FakeRoleRepository { Catalog = [platformPermission] };
        roles.Seed(role);

        var result = await AcceptInvitationHandler.Handle(
            new AcceptInvitationCommand(RawToken, "Olga", "Operator", "Str0ng-Passw0rd!"),
            new FakeInvitationRepository(invitation),
            new FakeInvitationTokenService(),
            new FakeUserRepository(),
            new FakeTenantRegistry(platform),
            new FakePasswordHasher(),
            roles,
            new FakeLoginThrottler(),
            new FakeAuthAuditWriter(),
            new FakeRequestContext(),
            new FakeUnitOfWork(),
            new FakeMessageBus(),
            new FakeCorrelationContext(),
            ApplicationAccessTestKit.Gate(),
            PortalAccountsTestKit.Open(),
            Microsoft.Extensions.Options.Options.Create(
                new BuildingBlocks.Messaging.PlatformIntegrationEvents.PlatformAuditOptions()
            ),
            new FixedBreachCheck(false),
            CancellationToken.None
        );

        Assert.True(result.IsSuccess, result.IsFailure ? result.Error.Message : null);
        Assert.Equal([role.Id], roles.AppliedRoleIds);
    }

    [Fact]
    public async Task AcceptInvitation_without_roles_does_not_publish_UserRolesChanged()
    {
        var tenantId = Guid.NewGuid();
        var tenant = Tenant.Register(tenantId, "Acme", "acme", TenantKind.Customer, "America/Santo_Domingo").Value;

        // Sin RoleIdsJson y sin rol de sistema para PlatformAdmin: ResolveInvitationRoleIds
        // devuelve vacío, y el switch de rol de sistema no cubre PlatformAdmin.
        var invitation = Invitation
            .Create(
                Tenant.Register(PlatformTenant.Id, "Platform", "platform", TenantKind.Platform, "UTC").Value.Id,
                "admin@example.com",
                UserActorType.PlatformAdmin,
                customerId: null,
                invitedByUserId: Guid.NewGuid(),
                tokenHash: FixedTokenHash,
                expiresAtUtc: DateTime.UtcNow.AddDays(1)
            )
            .Value;

        var users = new FakeUserRepository();
        var roles = new FakeRoleRepository();
        var bus = new FakeMessageBus();

        var command = new AcceptInvitationCommand(
            InvitationToken: RawToken,
            Name: "Platform",
            LastName: "Owner",
            Password: "Str0ng-Passw0rd!"
        );

        var result = await AcceptInvitationHandler.Handle(
            command,
            new FakeInvitationRepository(invitation),
            new FakeInvitationTokenService(),
            users,
            new FakeTenantRegistry(
                Tenant.Register(PlatformTenant.Id, "Platform", "platform", TenantKind.Platform, "UTC").Value
            ),
            new FakePasswordHasher(),
            roles,
            new FakeLoginThrottler(),
            new FakeAuthAuditWriter(),
            new FakeRequestContext(),
            new FakeUnitOfWork(),
            bus,
            new FakeCorrelationContext(),
            ApplicationAccessTestKit.Gate(),
            PortalAccountsTestKit.Open(),
            Microsoft.Extensions.Options.Options.Create(
                new BuildingBlocks.Messaging.PlatformIntegrationEvents.PlatformAuditOptions()
            ),
            new FixedBreachCheck(false),
            CancellationToken.None
        );

        Assert.True(result.IsSuccess, result.IsFailure ? result.Error.Message : null);
        Assert.NotNull(users.Added);
        Assert.Equal(0, users.Added!.PermissionsVersion);
        Assert.Null(users.Added.PermissionsBackfilledAt);
        Assert.Empty(bus.Published.OfType<UserRolesChangedIntegrationEvent>());
    }

    /// <summary>
    /// El camino más común en producción: una invitación SIN RoleIdsJson explícito, donde
    /// ResolveInvitationRoleIds cae al switch de rol de sistema por ActorType
    /// (GetSystemRoleAsync) — código distinto al de RoleIdsJson explícito, y hasta ahora sin
    /// cobertura para TenantEmployee/CustomerPortal.
    /// </summary>
    [Theory]
    [InlineData(UserActorType.TenantEmployee, Role.SystemEmployee)]
    [InlineData(UserActorType.CustomerPortal, Role.SystemCustomerPortal)]
    public async Task AcceptInvitation_falls_back_to_system_role_and_still_bumps_version(
        UserActorType actorType,
        string systemRoleName
    )
    {
        var tenantId = Guid.NewGuid();
        var tenant = Tenant.Register(tenantId, "Acme", "acme", TenantKind.Customer, "America/Santo_Domingo").Value;
        var customerId = actorType == UserActorType.CustomerPortal ? Guid.NewGuid() : (Guid?)null;

        var permission = StaffPermission();
        var systemRole = Role.Create(tenantId, systemRoleName, null, isSystem: true).Value;
        // seeding: true — los roles de sistema solo aceptan SetPermissions vía el seeder
        // (SystemRolePermissionsSyncService), no por edición normal (Role.System si no).
        Assert.True(systemRole.SetPermissions([permission.Id], seeding: true).IsSuccess);

        // Sin RoleIdsJson: obliga a pasar por GetSystemRoleAsync, no por el camino ya probado.
        var invitation = Invitation
            .Create(
                tenantId,
                "newhire@example.com",
                actorType,
                customerId: customerId,
                invitedByUserId: Guid.NewGuid(),
                tokenHash: FixedTokenHash,
                expiresAtUtc: DateTime.UtcNow.AddDays(1)
            )
            .Value;

        var users = new FakeUserRepository();
        var roles = new FakeRoleRepository { Catalog = [permission] };
        roles.Seed(systemRole);
        var bus = new FakeMessageBus();

        var command = new AcceptInvitationCommand(
            InvitationToken: RawToken,
            Name: "Ana",
            LastName: "Gomez",
            Password: "Str0ng-Passw0rd!"
        );

        var result = await AcceptInvitationHandler.Handle(
            command,
            new FakeInvitationRepository(invitation),
            new FakeInvitationTokenService(),
            users,
            new FakeTenantRegistry(tenant),
            new FakePasswordHasher(),
            roles,
            new FakeLoginThrottler(),
            new FakeAuthAuditWriter(),
            new FakeRequestContext(),
            new FakeUnitOfWork(),
            bus,
            new FakeCorrelationContext(),
            ApplicationAccessTestKit.Gate(),
            PortalAccountsTestKit.Open(),
            Microsoft.Extensions.Options.Options.Create(
                new BuildingBlocks.Messaging.PlatformIntegrationEvents.PlatformAuditOptions()
            ),
            new FixedBreachCheck(false),
            CancellationToken.None
        );

        Assert.True(result.IsSuccess, result.IsFailure ? result.Error.Message : null);
        Assert.NotNull(users.Added);
        Assert.Equal(1, users.Added!.PermissionsVersion);
        Assert.NotNull(users.Added.PermissionsBackfilledAt);

        var rolesChanged = Assert.Single(bus.Published.OfType<UserRolesChangedIntegrationEvent>());
        Assert.Equal(users.Added.Id, rolesChanged.UserId);
        Assert.Contains(systemRole.Id, rolesChanged.RoleIds);
        Assert.Contains(permission.Code, rolesChanged.PermissionCodes);
    }

    /// <summary>El cliente nace sin ver grabaciones: su rol lo da, pero lleva el bloqueo hasta que la oficina lo quite.</summary>
    [Theory]
    [InlineData(UserActorType.CustomerPortal, Role.SystemCustomerPortal, false)]
    [InlineData(UserActorType.TenantEmployee, Role.SystemEmployee, true)]
    public async Task AcceptInvitation_starts_the_portal_client_without_recordings(
        UserActorType actorType,
        string systemRoleName,
        bool keepsPermission
    )
    {
        var tenantId = Guid.NewGuid();
        var tenant = Tenant.Register(tenantId, "Acme", "acme", TenantKind.Customer, "America/Santo_Domingo").Value;
        var recordingsId = PermissionCatalog.IdOf(PermissionCatalog.PortalRecordingsView);
        var recordings = Permission.Seed(
            recordingsId,
            PermissionCatalog.PortalRecordingsView,
            "portal",
            "desc",
            isCustomerPortal: true
        );
        var systemRole = Role.Create(tenantId, systemRoleName, null, isSystem: true).Value;
        Assert.True(systemRole.SetPermissions([recordingsId], seeding: true).IsSuccess);
        var invitation = Invitation
            .Create(
                tenantId,
                "client@example.com",
                actorType,
                customerId: actorType == UserActorType.CustomerPortal ? Guid.NewGuid() : null,
                invitedByUserId: Guid.NewGuid(),
                tokenHash: FixedTokenHash,
                expiresAtUtc: DateTime.UtcNow.AddDays(1)
            )
            .Value;
        var roles = new FakeRoleRepository { Catalog = [recordings] };
        roles.Seed(systemRole);
        var bus = new FakeMessageBus();

        var result = await AcceptInvitationHandler.Handle(
            new AcceptInvitationCommand(RawToken, "Ana", "Gomez", "Str0ng-Passw0rd!"),
            new FakeInvitationRepository(invitation),
            new FakeInvitationTokenService(),
            new FakeUserRepository(),
            new FakeTenantRegistry(tenant),
            new FakePasswordHasher(),
            roles,
            new FakeLoginThrottler(),
            new FakeAuthAuditWriter(),
            new FakeRequestContext(),
            new FakeUnitOfWork(),
            bus,
            new FakeCorrelationContext(),
            ApplicationAccessTestKit.Gate(),
            PortalAccountsTestKit.Open(),
            Microsoft.Extensions.Options.Options.Create(
                new BuildingBlocks.Messaging.PlatformIntegrationEvents.PlatformAuditOptions()
            ),
            new FixedBreachCheck(false),
            CancellationToken.None
        );

        Assert.True(result.IsSuccess, result.IsFailure ? result.Error.Message : null);
        var codes = Assert.Single(bus.Published.OfType<UserRolesChangedIntegrationEvent>()).PermissionCodes;
        Assert.Equal(keepsPermission, codes.Contains(PermissionCatalog.PortalRecordingsView));
        Assert.Equal(keepsPermission ? [] : [recordingsId], roles.AppliedDenies);
    }

    // La oficina registró el nombre del cliente: aceptar ignora el que llegue en el body.
    [Fact]
    public async Task AcceptInvitation_for_the_portal_keeps_the_name_the_office_registered()
    {
        var tenantId = Guid.NewGuid();
        var tenant = Tenant.Register(tenantId, "Acme", "acme", TenantKind.Customer, "America/Santo_Domingo").Value;
        var systemRole = Role.Create(tenantId, Role.SystemCustomerPortal, null, isSystem: true).Value;
        var invitation = Invitation
            .Create(
                tenantId,
                "client@example.com",
                UserActorType.CustomerPortal,
                customerId: Guid.NewGuid(),
                invitedByUserId: Guid.NewGuid(),
                tokenHash: FixedTokenHash,
                expiresAtUtc: DateTime.UtcNow.AddDays(1)
            )
            .Value;
        invitation.RecordInviteeName("Ana", "Gomez");
        var users = new FakeUserRepository();
        var roles = new FakeRoleRepository();
        roles.Seed(systemRole);

        var result = await AcceptInvitationHandler.Handle(
            new AcceptInvitationCommand(RawToken, "Someone", "Else", "Str0ng-Passw0rd!"),
            new FakeInvitationRepository(invitation),
            new FakeInvitationTokenService(),
            users,
            new FakeTenantRegistry(tenant),
            new FakePasswordHasher(),
            roles,
            new FakeLoginThrottler(),
            new FakeAuthAuditWriter(),
            new FakeRequestContext(),
            new FakeUnitOfWork(),
            new FakeMessageBus(),
            new FakeCorrelationContext(),
            ApplicationAccessTestKit.Gate(),
            PortalAccountsTestKit.Open(),
            Microsoft.Extensions.Options.Options.Create(
                new BuildingBlocks.Messaging.PlatformIntegrationEvents.PlatformAuditOptions()
            ),
            new FixedBreachCheck(false),
            CancellationToken.None
        );

        Assert.True(result.IsSuccess, result.IsFailure ? result.Error.Message : null);
        Assert.Equal("Ana", users.Added!.Name);
        Assert.Equal("Gomez", users.Added.LastName);
    }

    // El operador acepta con el nombre con que se le invitó, aunque el body traiga otro.
    [Fact]
    public async Task AcceptInvitation_for_an_operator_keeps_the_invited_name()
    {
        var tenant = Tenant
            .Register(PlatformTenant.Id, "Platform", "platform", TenantKind.Platform, "America/New_York")
            .Value;
        var invitation = Invitation
            .Create(
                PlatformTenant.Id,
                "carlos@example.com",
                UserActorType.PlatformAdmin,
                customerId: null,
                invitedByUserId: Guid.NewGuid(),
                tokenHash: FixedTokenHash,
                expiresAtUtc: DateTime.UtcNow.AddDays(1)
            )
            .Value;
        invitation.RecordInviteeName("Carlos", "Diaz");
        var users = new FakeUserRepository();

        var result = await AcceptInvitationHandler.Handle(
            new AcceptInvitationCommand(RawToken, "Someone", "Else", "Str0ng-Passw0rd!"),
            new FakeInvitationRepository(invitation),
            new FakeInvitationTokenService(),
            users,
            new FakeTenantRegistry(tenant),
            new FakePasswordHasher(),
            new FakeRoleRepository(),
            new FakeLoginThrottler(),
            new FakeAuthAuditWriter(),
            new FakeRequestContext(),
            new FakeUnitOfWork(),
            new FakeMessageBus(),
            new FakeCorrelationContext(),
            ApplicationAccessTestKit.Gate(),
            PortalAccountsTestKit.Open(),
            Microsoft.Extensions.Options.Options.Create(
                new BuildingBlocks.Messaging.PlatformIntegrationEvents.PlatformAuditOptions()
            ),
            new FixedBreachCheck(false),
            CancellationToken.None
        );

        Assert.True(result.IsSuccess, result.IsFailure ? result.Error.Message : null);
        Assert.Equal("Carlos", users.Added!.Name);
        Assert.Equal("Diaz", users.Added.LastName);
    }

    // Inv. 05 A6: aceptar la invitación dice a qué aplicaciones del cliente puede ir (solo app → «abre la app»).
    [Fact]
    public async Task AcceptInvitation_for_the_portal_says_which_client_applications_are_available()
    {
        var tenantId = Guid.NewGuid();
        var tenant = Tenant.Register(tenantId, "Acme", "acme", TenantKind.Customer, "America/Santo_Domingo").Value;
        var systemRole = Role.Create(tenantId, Role.SystemCustomerPortal, null, isSystem: true).Value;
        var invitation = Invitation
            .Create(
                tenantId,
                "client@example.com",
                UserActorType.CustomerPortal,
                customerId: Guid.NewGuid(),
                invitedByUserId: Guid.NewGuid(),
                tokenHash: FixedTokenHash,
                expiresAtUtc: DateTime.UtcNow.AddDays(1)
            )
            .Value;
        var roles = new FakeRoleRepository();
        roles.Seed(systemRole);
        var limits = new InMemoryPlanLimitsStore();
        limits.Set(tenantId, clientPortal: false, clientMobile: true);

        var result = await AcceptInvitationHandler.Handle(
            new AcceptInvitationCommand(RawToken, "Ana", "Gomez", "Str0ng-Passw0rd!"),
            new FakeInvitationRepository(invitation),
            new FakeInvitationTokenService(),
            new FakeUserRepository(),
            new FakeTenantRegistry(tenant),
            new FakePasswordHasher(),
            roles,
            new FakeLoginThrottler(),
            new FakeAuthAuditWriter(),
            new FakeRequestContext(),
            new FakeUnitOfWork(),
            new FakeMessageBus(),
            new FakeCorrelationContext(),
            ApplicationAccessTestKit.Gate(limits),
            PortalAccountsTestKit.Open(),
            Microsoft.Extensions.Options.Options.Create(
                new BuildingBlocks.Messaging.PlatformIntegrationEvents.PlatformAuditOptions()
            ),
            new FixedBreachCheck(false),
            CancellationToken.None
        );

        Assert.True(result.IsSuccess, result.IsFailure ? result.Error.Message : null);
        Assert.Equal(["client_mobile"], result.Value.ClientApplications);
    }

    /// <summary>
    /// D-8: alguien que se retiró puede volver a la oficina con el mismo email. La invitación crea una cuenta
    /// NUEVA (otro Guid); la retirada queda intacta como registro histórico y el login resuelve la nueva.
    /// </summary>
    [Fact]
    public async Task AcceptInvitation_for_an_offboarded_email_creates_a_new_account_and_keeps_the_old_one()
    {
        var tenantId = Guid.NewGuid();
        var tenant = Tenant.Register(tenantId, "Acme", "acme", TenantKind.Customer, "America/Santo_Domingo").Value;
        var former = User.Register(
            tenantId,
            "Ana",
            "Gomez",
            "back@example.com",
            "hashed:old",
            UserActorType.TenantEmployee
        ).Value;
        former.Offboard(Guid.NewGuid(), DateTime.UtcNow);
        var users = new InMemoryUserRepository();
        users.Add(former);

        var systemRole = Role.Create(tenantId, Role.SystemEmployee, null, isSystem: true).Value;
        var roles = new FakeRoleRepository();
        roles.Seed(systemRole);
        var invitation = Invitation
            .Create(
                tenantId,
                "back@example.com",
                UserActorType.TenantEmployee,
                customerId: null,
                invitedByUserId: Guid.NewGuid(),
                tokenHash: FixedTokenHash,
                expiresAtUtc: DateTime.UtcNow.AddDays(1)
            )
            .Value;

        var result = await AcceptInvitationHandler.Handle(
            new AcceptInvitationCommand(RawToken, "Ana", "Gomez", "Str0ng-Passw0rd!"),
            new FakeInvitationRepository(invitation),
            new FakeInvitationTokenService(),
            users,
            new FakeTenantRegistry(tenant),
            new FakePasswordHasher(),
            roles,
            new FakeLoginThrottler(),
            new FakeAuthAuditWriter(),
            new FakeRequestContext(),
            new FakeUnitOfWork(),
            new FakeMessageBus(),
            new FakeCorrelationContext(),
            ApplicationAccessTestKit.Gate(),
            PortalAccountsTestKit.Open(),
            Microsoft.Extensions.Options.Options.Create(
                new BuildingBlocks.Messaging.PlatformIntegrationEvents.PlatformAuditOptions()
            ),
            new FixedBreachCheck(false),
            CancellationToken.None
        );

        Assert.True(result.IsSuccess, result.IsFailure ? result.Error.Message : null);
        var current = await users.GetByEmailAsync(tenantId, "back@example.com", UserAccountKind.Staff);
        Assert.NotNull(current);
        Assert.NotEqual(former.Id, current!.Id);
        Assert.True(current.IsActive);
        Assert.Equal(UserStatus.Offboarded, former.Status);
        Assert.Equal("back@example.com", former.Email);
    }
}
