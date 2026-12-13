using BuildingBlocks.Authorization;
using BuildingBlocks.Results;
using BuildingBlocks.Tenancy;
using TaxVision.Auth.Application.Abstractions;
using TaxVision.Auth.Application.Common;
using TaxVision.Auth.Application.Operators.Commands;
using TaxVision.Auth.Application.Roles.Queries;
using TaxVision.Auth.Domain.Roles;

namespace TaxVision.Auth.Application.Operators.Queries;

public sealed record GetPlatformRolesQuery;

public sealed record GetPlatformRoleQuery(Guid RoleId);

/// <summary>Catálogo completo con <c>Grantable</c> medido por el techo de plataforma, no por el de oficina.</summary>
public sealed record GetPlatformPermissionsCatalogQuery;

/// <summary>Roles de la oficina de plataforma (V2-F1-L09). El tenant es fijo: nunca sale de la ruta ni del token.</summary>
public static class GetPlatformRolesHandler
{
    public static async Task<IReadOnlyList<PlatformRoleResponse>> Handle(
        GetPlatformRolesQuery query,
        IRoleRepository roles,
        CancellationToken ct
    )
    {
        var platformRoles = await roles.GetByTenantAsync(PlatformTenant.Id, ct);
        var catalog = await roles.GetPermissionsCatalogAsync(ct);
        return platformRoles
            .Select(role => PlatformRoleHandlers.ToResponse(role, catalog))
            .OrderBy(role => role.Name)
            .ToList();
    }
}

public static class GetPlatformRoleHandler
{
    public static async Task<Result<PlatformRoleResponse>> Handle(
        GetPlatformRoleQuery query,
        IRoleRepository roles,
        CancellationToken ct
    )
    {
        var role = await PlatformRoleHandlers.FindAsync(roles, query.RoleId, ct);
        return role is null
            ? Result.Failure<PlatformRoleResponse>(PlatformRoleHandlers.NotFound)
            : Result.Success(PlatformRoleHandlers.ToResponse(role, await roles.GetPermissionsCatalogAsync(ct)));
    }
}

public static class GetPlatformPermissionsCatalogHandler
{
    public static async Task<IReadOnlyList<PermissionResponse>> Handle(
        GetPlatformPermissionsCatalogQuery query,
        IRoleRepository roles,
        CancellationToken ct
    )
    {
        var catalog = await roles.GetPermissionsCatalogAsync(ct);
        return catalog
            .Select(permission => new PermissionResponse(
                permission.Id,
                permission.Code,
                permission.Module,
                permission.Description,
                permission.IsCustomerPortal
            )
            {
                IsAssignableByTenant = permission.IsAssignableByTenant,
                PlatformOnly = permission.PlatformOnly,
                IsDangerous = permission.IsDangerous,
                IsReserved = permission.IsReserved,
                GateModule = PermissionModuleMap.ModuleFor(permission.Code),
                AllowedActorTypes = permission.AllowedActorTypes.Select(actorType => actorType.ToString()).ToList(),
                Grantable =
                    PermissionCeiling.IsGrantableOnPlatform(permission)
                    && !PermissionCatalog.AdministratorOnlyCodes.Contains(permission.Code),
            })
            .OrderBy(permission => permission.Module)
            .ThenBy(permission => permission.Code)
            .ToList();
    }
}
