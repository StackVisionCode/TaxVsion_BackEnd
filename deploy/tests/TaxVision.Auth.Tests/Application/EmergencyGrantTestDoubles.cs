using TaxVision.Auth.Application.Abstractions;
using TaxVision.Auth.Domain.Platform;
using TaxVision.Auth.Domain.Roles;

namespace TaxVision.Auth.Tests.Application;

/// <summary>Concesiones de emergencia en memoria, con las mismas reglas de vigencia que las consultas de SQL.</summary>
internal sealed class InMemoryEmergencyAccessGrantRepository : IEmergencyAccessGrantRepository
{
    public List<EmergencyAccessGrant> Grants { get; } = [];

    public Task<EmergencyAccessGrant?> GetAsync(Guid id, CancellationToken ct) =>
        Task.FromResult(Grants.FirstOrDefault(grant => grant.Id == id));

    public Task<IReadOnlyList<EmergencyAccessGrant>> ListAsync(
        EmergencyAccessGrantStatus? status,
        CancellationToken ct
    ) =>
        Task.FromResult<IReadOnlyList<EmergencyAccessGrant>>(
            Grants.Where(grant => status is null || grant.Status == status).ToList()
        );

    public Task<IReadOnlyList<EmergencyAccessGrant>> GetActiveForUserAsync(
        Guid userId,
        DateTime nowUtc,
        CancellationToken ct
    ) =>
        Task.FromResult<IReadOnlyList<EmergencyAccessGrant>>(
            Grants.Where(grant => grant.RequesterUserId == userId && grant.IsActiveAt(nowUtc)).ToList()
        );

    public Task<EmergencyAccessGrant?> GetActiveGrantForAsync(
        Guid userId,
        Guid targetTenantId,
        DateTime nowUtc,
        CancellationToken ct
    ) =>
        Task.FromResult(
            Grants.FirstOrDefault(grant =>
                grant.RequesterUserId == userId && grant.TargetTenantId == targetTenantId && grant.IsActiveAt(nowUtc)
            )
        );

    public Task<bool> HasOpenForAsync(Guid requesterUserId, Guid targetTenantId, CancellationToken ct) =>
        Task.FromResult(
            Grants.Any(grant =>
                grant.RequesterUserId == requesterUserId && grant.TargetTenantId == targetTenantId && grant.IsOpen
            )
        );

    public Task<IReadOnlyList<Guid>> GetDueAsync(DateTime nowUtc, int take, CancellationToken ct) =>
        Task.FromResult<IReadOnlyList<Guid>>(
            Grants.Where(grant => grant.IsDueAt(nowUtc)).Take(take).Select(grant => grant.Id).ToList()
        );

    public Task AddAsync(EmergencyAccessGrant grant, CancellationToken ct)
    {
        Grants.Add(grant);
        return Task.CompletedTask;
    }
}

/// <summary>Permisos efectivos fijos por usuario; sin roles asignados.</summary>
internal sealed class FixedPermissionsRoleRepository : IRoleRepository
{
    private readonly NoRolesRepository _none = new();

    public Dictionary<Guid, string[]> Codes { get; } = [];

    public Task<IReadOnlyList<string>> GetEffectivePermissionCodesAsync(Guid userId, CancellationToken ct = default) =>
        Task.FromResult<IReadOnlyList<string>>(Codes.TryGetValue(userId, out var codes) ? codes : []);

    public Task<IReadOnlyList<Role>> GetUserRolesAsync(Guid userId, CancellationToken ct = default) =>
        _none.GetUserRolesAsync(userId, ct);

    public Task<IReadOnlyList<Guid>> GetDeniedPermissionIdsAsync(Guid userId, CancellationToken ct = default) =>
        _none.GetDeniedPermissionIdsAsync(userId, ct);

    public Task<IReadOnlyList<UserPermissionDeny>> GetActiveDeniesAsync(Guid userId, CancellationToken ct = default) =>
        _none.GetActiveDeniesAsync(userId, ct);

    public Task<IReadOnlyList<(Guid UserId, Guid TenantId)>> GetUsersWithExpiredDeniesAsync(
        DateTime nowUtc,
        int take,
        CancellationToken ct = default
    ) => _none.GetUsersWithExpiredDeniesAsync(nowUtc, take, ct);

    public Task<int> RemoveExpiredDeniesAsync(Guid userId, DateTime nowUtc, CancellationToken ct = default) =>
        _none.RemoveExpiredDeniesAsync(userId, nowUtc, ct);

    public Task<IReadOnlyDictionary<Guid, IReadOnlyList<Role>>> GetRolesByUsersAsync(
        IReadOnlyCollection<Guid> userIds,
        CancellationToken ct = default
    ) => _none.GetRolesByUsersAsync(userIds, ct);

    public Task<IReadOnlyDictionary<Guid, IReadOnlyList<Guid>>> GetDeniedPermissionIdsByUsersAsync(
        IReadOnlyCollection<Guid> userIds,
        CancellationToken ct = default
    ) => _none.GetDeniedPermissionIdsByUsersAsync(userIds, ct);

    public Task<Role?> GetByIdAsync(Guid roleId, CancellationToken ct = default) => _none.GetByIdAsync(roleId, ct);

    public Task<IReadOnlyList<Role>> GetByTenantAsync(Guid tenantId, CancellationToken ct = default) =>
        _none.GetByTenantAsync(tenantId, ct);

    public Task<IReadOnlyList<Role>> GetByIdsAsync(
        Guid tenantId,
        IReadOnlyCollection<Guid> roleIds,
        CancellationToken ct = default
    ) => _none.GetByIdsAsync(tenantId, roleIds, ct);

    public Task AddAsync(Role role, CancellationToken ct = default) => _none.AddAsync(role, ct);

    public Task<bool> NameExistsAsync(Guid tenantId, string name, CancellationToken ct = default) =>
        _none.NameExistsAsync(tenantId, name, ct);

    public Task<int> CountUsersInRoleAsync(Guid roleId, CancellationToken ct = default) =>
        _none.CountUsersInRoleAsync(roleId, ct);

    public Task<IReadOnlyList<Permission>> GetPermissionsCatalogAsync(CancellationToken ct = default) =>
        _none.GetPermissionsCatalogAsync(ct);

    public Task ReplaceUserRolesAsync(
        Guid userId,
        IReadOnlyCollection<Guid> roleIds,
        Guid? assignedByUserId,
        CancellationToken ct = default
    ) => _none.ReplaceUserRolesAsync(userId, roleIds, assignedByUserId, ct);

    public Task ReplaceUserDeniesAsync(
        Guid userId,
        IReadOnlyCollection<PermissionDenyInput> denies,
        Guid? deniedByUserId,
        CancellationToken ct = default
    ) => _none.ReplaceUserDeniesAsync(userId, denies, deniedByUserId, ct);

    public Task EnsureSystemRolesAsync(Guid tenantId, CancellationToken ct = default) =>
        _none.EnsureSystemRolesAsync(tenantId, ct);

    public Task EnsureSystemRolesCommittedAsync(Guid tenantId, CancellationToken ct = default) =>
        _none.EnsureSystemRolesCommittedAsync(tenantId, ct);

    public Task<Role?> GetSystemRoleAsync(Guid tenantId, string systemRoleName, CancellationToken ct = default) =>
        _none.GetSystemRoleAsync(tenantId, systemRoleName, ct);
}

/// <summary>Owners fijos de la plataforma.</summary>
internal sealed class FixedPlatformOwners(params Guid[] owners) : IPlatformOwners
{
    public Task<bool> IsOwnerAsync(Guid userId, CancellationToken ct) => Task.FromResult(owners.Contains(userId));

    public Task<int> CountActiveAsync(CancellationToken ct) => Task.FromResult(owners.Length);

    public Task<IReadOnlyList<Guid>> GetActiveIdsAsync(CancellationToken ct) =>
        Task.FromResult<IReadOnlyList<Guid>>(owners);
}
