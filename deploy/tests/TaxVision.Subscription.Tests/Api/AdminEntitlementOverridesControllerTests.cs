using System.Reflection;
using BuildingBlocks.Authorization;
using BuildingBlocks.Web.ActorTypeAuthorization;
using Microsoft.AspNetCore.Mvc.Routing;
using TaxVision.Subscription.Api.Controllers.Admin;

namespace TaxVision.Subscription.Tests.Api;

/// <summary>V2-F6-L01: conceder una feature o un módulo por excepción tiene su propio endpoint y su propio permiso.</summary>
public sealed class AdminEntitlementOverridesControllerTests
{
    [Fact]
    public void Feature_override_has_its_own_endpoint()
    {
        var put = Action("PUT", "features/{key}");
        var delete = Action("DELETE", "features/{key}");

        Assert.Equal([SubscriptionPermissions.EntitlementsGrantFeature], Permissions(put));
        Assert.Equal([SubscriptionPermissions.EntitlementsGrantFeature], Permissions(delete));
        Assert.Equal([PlatformPermissions.SubscriptionsOverridesManage], Permissions(Action("PUT", "{key}")));
    }

    private static MethodInfo Action(string verb, string template) =>
        typeof(AdminEntitlementOverridesController)
            .GetMethods(BindingFlags.Public | BindingFlags.Instance | BindingFlags.DeclaredOnly)
            .Single(method =>
                method
                    .GetCustomAttributes<HttpMethodAttribute>()
                    .Any(attribute => attribute.Template == template && attribute.HttpMethods.Contains(verb))
            );

    private static string[] Permissions(MethodInfo action) =>
        typeof(AdminEntitlementOverridesController)
            .GetCustomAttributes<HasPermissionAttribute>()
            .Concat(action.GetCustomAttributes<HasPermissionAttribute>())
            .Select(attribute => attribute.Policy![HasPermissionAttribute.PolicyPrefix.Length..])
            .ToArray();
}
