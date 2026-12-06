using System.Reflection;
using BuildingBlocks.ActorTypeAuthorization;
using BuildingBlocks.Authorization;
using BuildingBlocks.Web.ActorTypeAuthorization;
using BuildingBlocks.Web.Security;
using Microsoft.AspNetCore.Mvc;
using TaxVision.Auth.Api.Controllers;

namespace TaxVision.Auth.Tests.Api;

/// <summary>V2-F1-L09: roles de operador con permisos de plataforma, nunca con roles.manage de oficina.</summary>
public sealed class PlatformRolesControllerTests
{
    [Theory]
    [InlineData(nameof(PlatformRolesController.GetRoles))]
    [InlineData(nameof(PlatformRolesController.GetRole))]
    [InlineData(nameof(PlatformRolesController.GetPermissions))]
    public void Reads_require_roles_read(string action)
    {
        var method = typeof(PlatformRolesController).GetMethod(action)!;

        Assert.Equal([PlatformPermissions.RolesRead], PermissionsOf(method));
        Assert.Null(method.GetCustomAttribute<RequireRecentAuthenticationAttribute>());
    }

    [Theory]
    [InlineData(nameof(PlatformRolesController.Create))]
    [InlineData(nameof(PlatformRolesController.Update))]
    [InlineData(nameof(PlatformRolesController.Deactivate))]
    public void Writes_require_roles_manage_and_recent_authentication(string action)
    {
        var method = typeof(PlatformRolesController).GetMethod(action)!;

        Assert.Equal([PlatformPermissions.RolesManage], PermissionsOf(method));
        Assert.NotNull(method.GetCustomAttribute<RequireRecentAuthenticationAttribute>());
    }

    [Fact]
    public void Only_operators_reach_the_platform_routes()
    {
        var controller = typeof(PlatformRolesController);

        Assert.Equal([ActorType.PlatformAdmin], controller.GetCustomAttribute<AllowActorTypesAttribute>()!.ActorTypes);
        Assert.Equal("auth/platform/roles", controller.GetCustomAttribute<RouteAttribute>()!.Template);
        Assert.Empty(controller.GetCustomAttributes<HasPermissionAttribute>());
    }

    private static IEnumerable<string> PermissionsOf(MethodInfo method) =>
        method
            .GetCustomAttributes<HasPermissionAttribute>()
            .Select(attribute => attribute.Policy![HasPermissionAttribute.PolicyPrefix.Length..]);
}
