using BuildingBlocks.Results;
using BuildingBlocks.Tenancy;
using TaxVision.Auth.Application.Abstractions;
using TaxVision.Auth.Domain.Roles;

namespace TaxVision.Auth.Application.Common;

/// <summary>
/// Reglas del rol Platform Owner (DV2-01, DV2-04): nunca cero Owners activos, solo un Owner actúa sobre otro
/// Owner y el rol entra o sale solo por su endpoint. Fuera de la oficina de plataforma no hace nada.
/// </summary>
public static class PlatformOwnerGuard
{
    public static readonly Error LastOwner = new(
        "Platform.LastOwner",
        "The platform must keep at least one active owner."
    );

    public static readonly Error OwnerTargetRequiresOwner = new(
        "Platform.OwnerTargetRequiresOwner",
        "Only an owner can change another owner."
    );

    public static readonly Error OwnerViaDedicatedEndpoint = new(
        "Role.OwnerViaDedicatedEndpoint",
        "The Platform Owner role can only be granted or revoked through its own action."
    );

    public static readonly Error SelfAssignment = new(
        "Platform.SelfAssignment",
        "You cannot change your own owner role."
    );

    public static readonly Error OwnerRequired = new(
        "Platform.OwnerRequired",
        "Only an owner can grant or revoke the owner role."
    );

    /// <summary>Desactivar o retirar: solo un Owner retira a un Owner y nunca el último (bajo el candado de la oficina).</summary>
    public static async Task<Result> EnsureCanRemoveAsync(
        Guid tenantId,
        Guid callerId,
        Guid targetId,
        IPlatformOwners owners,
        ITenantAdminLock adminLock,
        CancellationToken ct
    )
    {
        var manage = await EnsureCanManageAsync(tenantId, callerId, targetId, owners, ct);
        if (manage.IsFailure || tenantId != PlatformTenant.Id || !await owners.IsOwnerAsync(targetId, ct))
            return manage;

        await adminLock.AcquireAsync(tenantId, ct);
        return EnsureAnotherOwnerRemains(await owners.CountActiveAsync(ct));
    }

    /// <summary>Roles, denies y demás cambios sobre un usuario: un no Owner no toca a un Owner.</summary>
    public static async Task<Result> EnsureCanManageAsync(
        Guid tenantId,
        Guid callerId,
        Guid targetId,
        IPlatformOwners owners,
        CancellationToken ct
    )
    {
        if (tenantId != PlatformTenant.Id || !await owners.IsOwnerAsync(targetId, ct))
            return Result.Success();
        return await owners.IsOwnerAsync(callerId, ct) ? Result.Success() : Result.Failure(OwnerTargetRequiresOwner);
    }

    /// <summary>Reemplazo de roles: el rol Owner no puede entrar ni salir por esta vía.</summary>
    public static async Task<Result> EnsureOwnerUnchangedAsync(
        Guid tenantId,
        Guid targetId,
        IReadOnlyCollection<Role> requestedRoles,
        IPlatformOwners owners,
        CancellationToken ct
    )
    {
        if (tenantId != PlatformTenant.Id)
            return Result.Success();
        var requested = requestedRoles.Any(IsOwnerRole);
        return requested == await owners.IsOwnerAsync(targetId, ct)
            ? Result.Success()
            : Result.Failure(OwnerViaDedicatedEndpoint);
    }

    /// <summary>Invitaciones: el rol Owner nunca viaja en una invitación.</summary>
    public static Result EnsureNotOwnerRole(IEnumerable<Role> roles) =>
        roles.Any(IsOwnerRole) ? Result.Failure(OwnerViaDedicatedEndpoint) : Result.Success();

    public static Result EnsureAnotherOwnerRemains(int activeOwners) =>
        activeOwners <= 1 ? Result.Failure(LastOwner) : Result.Success();

    public static bool IsOwnerRole(Role role) =>
        role.IsSystem && role.TenantId == PlatformTenant.Id && role.Name == Role.SystemPlatformOwner;
}
