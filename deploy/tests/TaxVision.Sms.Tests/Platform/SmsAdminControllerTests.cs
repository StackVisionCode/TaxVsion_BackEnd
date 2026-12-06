using System.Reflection;
using BuildingBlocks.ActorTypeAuthorization;
using BuildingBlocks.Authorization;
using BuildingBlocks.Web.ActorTypeAuthorization;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using TaxVision.Sms.Api.Controllers;

namespace TaxVision.Sms.Tests.Platform;

/// <summary>V2-F8-L08: rutas de plataforma de Sms; un permiso de plataforma por acción.</summary>
public sealed class SmsAdminControllerTests
{
    [Fact]
    public void Lives_under_the_sms_prefix_and_only_for_platform_admins()
    {
        var route = typeof(SmsAdminController).GetCustomAttribute<RouteAttribute>();
        var actors = typeof(SmsAdminController).GetCustomAttribute<AllowActorTypesAttribute>();

        Assert.NotNull(route);
        Assert.StartsWith("sms/admin", route.Template, StringComparison.Ordinal);
        Assert.NotNull(typeof(SmsAdminController).GetCustomAttribute<AuthorizeAttribute>());
        Assert.NotNull(actors);
        Assert.Equal([ActorType.PlatformAdmin], actors.ActorTypes);
    }

    [Fact]
    public void Global_usage_requires_usage_global_read() =>
        Assert.Equal([PlatformPermissions.UsageGlobalRead], Permissions(nameof(SmsAdminController.GetUsage)));

    [Fact]
    public void Office_summary_requires_tenants_usage_read() =>
        Assert.Equal([PlatformPermissions.TenantsUsageRead], Permissions(nameof(SmsAdminController.GetTenantSummary)));

    // Permisos efectivos: los de la clase y los del método se exigen juntos.
    private static string[] Permissions(string action) =>
        typeof(SmsAdminController)
            .GetCustomAttributes<HasPermissionAttribute>(inherit: true)
            .Concat(
                typeof(SmsAdminController).GetMethod(action)!.GetCustomAttributes<HasPermissionAttribute>(inherit: true)
            )
            .Select(a => a.Policy![HasPermissionAttribute.PolicyPrefix.Length..])
            .ToArray();
}
