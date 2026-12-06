using System.Reflection;
using BuildingBlocks.ActorTypeAuthorization;
using BuildingBlocks.Authorization;
using BuildingBlocks.Web.ActorTypeAuthorization;
using BuildingBlocks.Web.Security;
using TaxVision.Auth.Api.Controllers;

namespace TaxVision.Auth.Tests.Api;

/// <summary>V2-F1-L13: leer con config.read; cambiar con authorization_mode.manage y reautenticación.</summary>
public sealed class PlatformAuthorizationModeControllerTests
{
    [Fact]
    public void Change_requires_its_permission_and_recent_authentication()
    {
        var method = typeof(PlatformAuthorizationModeController).GetMethod(
            nameof(PlatformAuthorizationModeController.Change)
        )!;

        Assert.Equal([PlatformPermissions.SecurityAuthorizationModeManage], PermissionsOf(method));
        Assert.NotNull(method.GetCustomAttribute<RequireRecentAuthenticationAttribute>());
    }

    [Theory]
    [InlineData(nameof(PlatformAuthorizationModeController.Get))]
    [InlineData(nameof(PlatformAuthorizationModeController.History))]
    public void Reads_require_config_read(string action)
    {
        var method = typeof(PlatformAuthorizationModeController).GetMethod(action)!;

        Assert.Equal([PlatformPermissions.ConfigRead], PermissionsOf(method));
    }

    [Fact]
    public void Only_operators_reach_the_controller()
    {
        var actors = typeof(PlatformAuthorizationModeController).GetCustomAttribute<AllowActorTypesAttribute>()!;

        Assert.Equal([ActorType.PlatformAdmin], actors.ActorTypes);
    }

    private static IEnumerable<string> PermissionsOf(MethodInfo method) =>
        method
            .GetCustomAttributes<HasPermissionAttribute>()
            .Select(attribute => attribute.Policy![HasPermissionAttribute.PolicyPrefix.Length..]);
}
