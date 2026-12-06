using System.Reflection;
using BuildingBlocks.Authorization;
using Microsoft.AspNetCore.Mvc.Routing;
using TaxVision.Growth.Api.Controllers;
using HasPermissionAttribute = BuildingBlocks.Web.ActorTypeAuthorization.HasPermissionAttribute;

namespace TaxVision.Growth.Tests.Api;

/// <summary>
/// Activar, reactivar y suspender códigos piden su permiso de plataforma; quien crea códigos no los activa.
/// </summary>
public sealed class GrowthPlatformPermissionTests
{
    [Theory]
    [InlineData(nameof(CodesController.Activate))]
    [InlineData(nameof(CodesController.Reactivate))]
    [InlineData(nameof(CodesController.Suspend))]
    public void Activation_actions_require_promotions_activate(string action) =>
        Assert.Equal([PlatformPermissions.PromotionsActivate], EffectivePermissions(typeof(CodesController), action));

    [Fact]
    public void Creating_a_code_does_not_grant_activating_it()
    {
        var create = EffectivePermissions(typeof(CodesController), nameof(CodesController.Create));
        var activate = EffectivePermissions(typeof(CodesController), nameof(CodesController.Activate));

        Assert.Equal([GrowthPermissions.CodesManage], create);
        Assert.Empty(create.Intersect(activate));
    }

    [Fact]
    public void Revoke_keeps_its_own_permission() =>
        Assert.Equal(
            [GrowthPermissions.CodesRevoke],
            EffectivePermissions(typeof(CodesController), nameof(CodesController.Revoke))
        );

    private static string[] EffectivePermissions(Type controller, string action)
    {
        var method = controller
            .GetMethods(BindingFlags.Public | BindingFlags.Instance | BindingFlags.DeclaredOnly)
            .Single(m => m.Name == action && m.GetCustomAttributes<HttpMethodAttribute>(inherit: true).Any());

        return controller
            .GetCustomAttributes<HasPermissionAttribute>(inherit: true)
            .Concat(method.GetCustomAttributes<HasPermissionAttribute>(inherit: true))
            .Select(a => a.Policy!["perm:".Length..])
            .ToArray();
    }
}
