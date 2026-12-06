using System.Reflection;
using BuildingBlocks.ActorTypeAuthorization;
using BuildingBlocks.Authorization;
using BuildingBlocks.Web.ActorTypeAuthorization;
using BuildingBlocks.Web.Security;
using Microsoft.AspNetCore.Mvc;
using TaxVision.Auth.Api.Controllers;

namespace TaxVision.Auth.Tests.Api;

/// <summary>V2-F4-L05: la revisión de accesos pide access_review.manage; registrarla, además, reautenticación.</summary>
public sealed class PlatformAccessReviewsControllerTests
{
    [Fact]
    public void Recording_requires_access_review_manage_and_recent_authentication()
    {
        var method = typeof(PlatformAccessReviewsController).GetMethod(nameof(PlatformAccessReviewsController.Record))!;

        Assert.Equal([PlatformPermissions.SecurityAccessReviewManage], PermissionsOf(method));
        Assert.NotNull(method.GetCustomAttribute<RequireRecentAuthenticationAttribute>());
        Assert.NotNull(method.GetCustomAttribute<HttpPostAttribute>());
    }

    [Theory]
    [InlineData(nameof(PlatformAccessReviewsController.List))]
    [InlineData(nameof(PlatformAccessReviewsController.Get))]
    public void Reading_requires_access_review_manage(string action)
    {
        var method = typeof(PlatformAccessReviewsController).GetMethod(action)!;

        Assert.Equal([PlatformPermissions.SecurityAccessReviewManage], PermissionsOf(method));
        Assert.NotNull(method.GetCustomAttribute<HttpGetAttribute>());
    }

    [Fact]
    public void Only_operators_reach_the_controller()
    {
        var type = typeof(PlatformAccessReviewsController);

        Assert.Equal([ActorType.PlatformAdmin], type.GetCustomAttribute<AllowActorTypesAttribute>()!.ActorTypes);
        Assert.Equal("auth/platform/access-reviews", type.GetCustomAttribute<RouteAttribute>()!.Template);
    }

    private static IEnumerable<string> PermissionsOf(MethodInfo method) =>
        method
            .GetCustomAttributes<HasPermissionAttribute>()
            .Select(attribute => attribute.Policy![HasPermissionAttribute.PolicyPrefix.Length..]);
}
