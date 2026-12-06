using System.Reflection;
using BuildingBlocks.ActorTypeAuthorization;
using BuildingBlocks.Authorization;
using BuildingBlocks.Web.ActorTypeAuthorization;
using BuildingBlocks.Web.Security;
using TaxVision.Auth.Api.Controllers;

namespace TaxVision.Auth.Tests.Api;

/// <summary>V2-F1-L10: invitar, reenviar y revocar exigen operators.manage con reautenticación; listar, operators.read.</summary>
public sealed class PlatformOperatorsControllerTests
{
    [Theory]
    [InlineData(nameof(PlatformOperatorsController.Invite))]
    [InlineData(nameof(PlatformOperatorsController.Resend))]
    [InlineData(nameof(PlatformOperatorsController.Revoke))]
    public void Writes_require_operators_manage_and_recent_authentication(string action)
    {
        var method = typeof(PlatformOperatorsController).GetMethod(action)!;

        Assert.Equal([PlatformPermissions.OperatorsManage], PermissionsOf(method));
        Assert.NotNull(method.GetCustomAttribute<RequireRecentAuthenticationAttribute>());
    }

    // V2-F1-L11: baja y reactivación con operators.manage; roles con operators.roles.assign. Las tres con reautenticación.
    [Theory]
    [InlineData(nameof(PlatformOperatorsController.Deactivate), PlatformPermissions.OperatorsManage)]
    [InlineData(nameof(PlatformOperatorsController.Reactivate), PlatformPermissions.OperatorsManage)]
    [InlineData(nameof(PlatformOperatorsController.ChangeRoles), PlatformPermissions.OperatorsRolesAssign)]
    public void Lifecycle_requires_its_permission_and_recent_authentication(string action, string permission)
    {
        var method = typeof(PlatformOperatorsController).GetMethod(action)!;

        Assert.Equal([permission], PermissionsOf(method));
        Assert.NotNull(method.GetCustomAttribute<RequireRecentAuthenticationAttribute>());
    }

    [Fact]
    public void Listing_requires_operators_read()
    {
        var method = typeof(PlatformOperatorsController).GetMethod(
            nameof(PlatformOperatorsController.ListInvitations)
        )!;

        Assert.Equal([PlatformPermissions.OperatorsRead], PermissionsOf(method));
        Assert.Null(method.GetCustomAttribute<RequireRecentAuthenticationAttribute>());
    }

    [Fact]
    public void Only_operators_reach_the_controller()
    {
        var actors = typeof(PlatformOperatorsController).GetCustomAttribute<AllowActorTypesAttribute>()!;

        Assert.Equal([ActorType.PlatformAdmin], actors.ActorTypes);
    }

    private static IEnumerable<string> PermissionsOf(MethodInfo method) =>
        method
            .GetCustomAttributes<HasPermissionAttribute>()
            .Select(attribute => attribute.Policy![HasPermissionAttribute.PolicyPrefix.Length..]);
}
