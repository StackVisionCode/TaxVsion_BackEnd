using BuildingBlocks.Results;
using TaxVision.Auth.Application.Abstractions;
using TaxVision.Auth.Application.Roles.Commands;
using TaxVision.Auth.Domain.Roles;

namespace TaxVision.Auth.Application.Common;

/// <summary>
/// Techo de lo que un operador concede: si no es Owner, solo permisos que él mismo tiene. Cubre editar o crear
/// roles, invitar con roles y asignar roles, para que nadie se suba de privilegios por la puerta de al lado.
/// </summary>
public static class PlatformGrantCeiling
{
    public static readonly Error AboveOwn = new(
        "Platform.GrantAboveOwn",
        "You can only grant permissions that you already have."
    );

    public static async Task<Result> EnsureWithinCallerAsync(
        Guid callerId,
        IEnumerable<string> grantedCodes,
        IRoleRepository roles,
        IPlatformOwners owners,
        CancellationToken ct
    )
    {
        var granted = grantedCodes.ToHashSet(StringComparer.Ordinal);
        if (granted.Count == 0 || await owners.IsOwnerAsync(callerId, ct))
            return Result.Success();

        var own = (await roles.GetEffectivePermissionCodesAsync(callerId, ct)).ToHashSet(StringComparer.Ordinal);
        return granted.IsSubsetOf(own) ? Result.Success() : Result.Failure(AboveOwn);
    }

    public static IEnumerable<string> CodesOf(IEnumerable<Guid> permissionIds, IReadOnlyList<Permission> catalog)
    {
        var ids = permissionIds.ToHashSet();
        return catalog.Where(permission => ids.Contains(permission.Id)).Select(permission => permission.Code);
    }

    public static IEnumerable<string> CodesOf(IEnumerable<Role> granted, IReadOnlyList<Permission> catalog) =>
        granted.SelectMany(role => CreateRoleHandler.ResolvePermissionCodesFor(role, catalog));
}
