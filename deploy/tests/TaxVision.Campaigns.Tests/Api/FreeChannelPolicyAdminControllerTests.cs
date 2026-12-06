using System.Reflection;
using BuildingBlocks.Authorization;
using BuildingBlocks.Web.ActorTypeAuthorization;
using Microsoft.AspNetCore.Authorization;
using TaxVision.Campaigns.Api.Controllers;
using Xunit;

namespace TaxVision.Campaigns.Tests.Api;

/// <summary>Política de canales gratuitos: autenticación explícita y un permiso de plataforma por acción.</summary>
public sealed class FreeChannelPolicyAdminControllerTests
{
    [Fact]
    public void Controller_requires_authentication() =>
        Assert.Contains(
            typeof(FreeChannelPolicyAdminController).GetCustomAttributes<AuthorizeAttribute>(inherit: true),
            a => a.GetType() == typeof(AuthorizeAttribute)
        );

    [Fact]
    public void Get_requires_config_read() =>
        Assert.Equal([PlatformPermissions.ConfigRead], Permissions(nameof(FreeChannelPolicyAdminController.Get)));

    [Fact]
    public void History_requires_config_read() =>
        Assert.Equal([PlatformPermissions.ConfigRead], Permissions(nameof(FreeChannelPolicyAdminController.History)));

    [Fact]
    public void Put_requires_quota_policy_manage() =>
        Assert.Equal(
            [PlatformPermissions.QuotaPolicyManage],
            Permissions(nameof(FreeChannelPolicyAdminController.Change))
        );

    // Permisos efectivos: los de la clase y los del método se exigen juntos.
    private static string[] Permissions(string action) =>
        typeof(FreeChannelPolicyAdminController)
            .GetCustomAttributes<HasPermissionAttribute>(inherit: true)
            .Concat(
                typeof(FreeChannelPolicyAdminController)
                    .GetMethod(action)!
                    .GetCustomAttributes<HasPermissionAttribute>(inherit: true)
            )
            .Select(a => a.Policy![HasPermissionAttribute.PolicyPrefix.Length..])
            .ToArray();
}
