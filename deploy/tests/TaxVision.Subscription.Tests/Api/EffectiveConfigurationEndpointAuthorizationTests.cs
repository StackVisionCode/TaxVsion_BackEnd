using System.Reflection;
using BuildingBlocks.ActorTypeAuthorization;
using BuildingBlocks.Authorization;
using BuildingBlocks.Web.ActorTypeAuthorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Routing;
using TaxVision.Subscription.Api.Controllers.Admin;

namespace TaxVision.Subscription.Tests.Api;

/// <summary>
/// F11: la configuración efectiva, el consumo de una oficina y las excepciones sin vencimiento son solo de PlatformAdmin
/// con su permiso <c>platform.*</c> (V2-F6-L01); el catálogo de add-ons, con <c>platform.catalog.read</c>. Una oficina
/// nunca los llama.
/// </summary>
public sealed class EffectiveConfigurationEndpointAuthorizationTests
{
    [Theory]
    [InlineData(
        typeof(AdminTenantConfigurationController),
        "effective-configuration",
        PlatformPermissions.SubscriptionsRead
    )]
    [InlineData(typeof(AdminTenantConfigurationController), "usage", PlatformPermissions.TenantsUsageRead)]
    [InlineData(typeof(AdminOverridesController), "", PlatformPermissions.SubscriptionsRead)]
    public void Cross_tenant_reads_need_the_platform_actor_and_their_permission(
        Type controller,
        string template,
        string permission
    )
    {
        var action = controller
            .GetMethods(BindingFlags.Public | BindingFlags.Instance | BindingFlags.DeclaredOnly)
            .Single(method => (method.GetCustomAttribute<HttpGetAttribute>()?.Template ?? "") == template);

        AssertPlatformOnly(controller, action, permission);
    }

    [Fact]
    public void The_tenant_id_only_travels_in_platform_routes()
    {
        Assert.Equal(
            "admin/subscription/tenants/{tenantId:guid}",
            typeof(AdminTenantConfigurationController).GetCustomAttribute<RouteAttribute>()!.Template
        );
        Assert.Equal(
            "admin/subscription/overrides",
            typeof(AdminOverridesController).GetCustomAttribute<RouteAttribute>()!.Template
        );
    }

    [Fact]
    public void The_addon_catalog_listing_lives_with_the_catalog_permission()
    {
        var action = typeof(AddOnsAdminController).GetMethod(nameof(AddOnsAdminController.List))!;

        Assert.NotNull(action.GetCustomAttribute<HttpGetAttribute>());
        AssertPlatformOnly(typeof(AddOnsAdminController), action, PlatformPermissions.CatalogRead);
    }

    private static void AssertPlatformOnly(Type controller, MethodInfo action, string permission)
    {
        var actors =
            action.GetCustomAttribute<AllowActorTypesAttribute>()
            ?? controller.GetCustomAttribute<AllowActorTypesAttribute>();
        Assert.Equal([ActorType.PlatformAdmin], actors!.ActorTypes);
        var policies = action
            .GetCustomAttributes<HasPermissionAttribute>()
            .Concat(controller.GetCustomAttributes<HasPermissionAttribute>())
            .Select(attribute => attribute.Policy);
        Assert.Contains(HasPermissionAttribute.PolicyPrefix + permission, policies);
        Assert.Contains(action.GetCustomAttributes<HttpMethodAttribute>(), attribute => attribute is HttpGetAttribute);
    }
}
