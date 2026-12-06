using System.Reflection;
using BuildingBlocks.Authorization;
using BuildingBlocks.Web.ActorTypeAuthorization;
using BuildingBlocks.Web.Security;
using Microsoft.AspNetCore.Authorization;
using TaxVision.Campaigns.Api.Controllers;
using Xunit;

namespace TaxVision.Campaigns.Tests.Api;

/// <summary>Control del canal de una oficina: autenticación explícita y un permiso de plataforma por acción.</summary>
public sealed class CampaignChannelControlAdminControllerTests
{
    [Fact]
    public void Controller_requires_authentication() =>
        Assert.Contains(
            typeof(CampaignChannelControlAdminController).GetCustomAttributes<AuthorizeAttribute>(inherit: true),
            a => a.GetType() == typeof(AuthorizeAttribute)
        );

    [Fact]
    public void Get_requires_config_read() =>
        Assert.Equal([PlatformPermissions.ConfigRead], Permissions(nameof(CampaignChannelControlAdminController.Get)));

    [Fact]
    public void Put_requires_tenants_channels_manage() =>
        Assert.Equal(
            [PlatformPermissions.TenantsChannelsManage],
            Permissions(nameof(CampaignChannelControlAdminController.Set))
        );

    [Fact]
    public void Put_requires_recent_authentication() =>
        Assert.Equal(
            10,
            typeof(CampaignChannelControlAdminController)
                .GetMethod(nameof(CampaignChannelControlAdminController.Set))!
                .GetCustomAttribute<RequireRecentAuthenticationAttribute>()
                ?.Minutes
        );

    [Fact]
    public void Put_honors_the_idempotency_key() =>
        Assert.NotNull(
            typeof(CampaignChannelControlAdminController)
                .GetMethod(nameof(CampaignChannelControlAdminController.Set))!
                .GetCustomAttribute<TaxVision.Campaigns.Api.Idempotency.AdminIdempotentAttribute>()
        );

    // Permisos efectivos: los de la clase y los del método se exigen juntos.
    private static string[] Permissions(string action) =>
        typeof(CampaignChannelControlAdminController)
            .GetCustomAttributes<HasPermissionAttribute>(inherit: true)
            .Concat(
                typeof(CampaignChannelControlAdminController)
                    .GetMethod(action)!
                    .GetCustomAttributes<HasPermissionAttribute>(inherit: true)
            )
            .Select(a => a.Policy![HasPermissionAttribute.PolicyPrefix.Length..])
            .ToArray();
}
