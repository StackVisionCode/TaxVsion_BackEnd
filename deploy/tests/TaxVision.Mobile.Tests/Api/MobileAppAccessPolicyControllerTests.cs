using System.Reflection;
using BuildingBlocks.Authorization;
using BuildingBlocks.Web.ActorTypeAuthorization;
using TaxVision.Mobile.Api.Controllers;
using Xunit;

namespace TaxVision.Mobile.Tests.Api;

/// <summary>Política de acceso a la app del cliente: un permiso de plataforma por acción.</summary>
public sealed class MobileAppAccessPolicyControllerTests
{
    [Fact]
    public void Get_requires_config_read() =>
        Assert.Equal([PlatformPermissions.ConfigRead], Permissions(nameof(MobileAppAccessPolicyController.Get)));

    [Fact]
    public void History_requires_config_read() =>
        Assert.Equal([PlatformPermissions.ConfigRead], Permissions(nameof(MobileAppAccessPolicyController.History)));

    [Fact]
    public void Put_requires_applications_access_manage() =>
        Assert.Equal(
            [PlatformPermissions.ApplicationsAccessManage],
            Permissions(nameof(MobileAppAccessPolicyController.Change))
        );

    // Permisos efectivos: los de la clase y los del método se exigen juntos.
    private static string[] Permissions(string action) =>
        typeof(MobileAppAccessPolicyController)
            .GetCustomAttributes<HasPermissionAttribute>(inherit: true)
            .Concat(
                typeof(MobileAppAccessPolicyController)
                    .GetMethod(action)!
                    .GetCustomAttributes<HasPermissionAttribute>(inherit: true)
            )
            .Select(a => a.Policy![HasPermissionAttribute.PolicyPrefix.Length..])
            .ToArray();
}
