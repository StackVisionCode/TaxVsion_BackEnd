using System.Reflection;
using BuildingBlocks.ActorTypeAuthorization;
using BuildingBlocks.Authorization;
using BuildingBlocks.Web.ActorTypeAuthorization;
using BuildingBlocks.Web.Security;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Routing;
using TaxVision.Auth.Api.Controllers;

namespace TaxVision.Auth.Tests.Api;

/// <summary>
/// V2-F3-L06: leer el aviso vigente y firmarlo no pide permiso (cada operador sobre sí mismo); la lista pide
/// attestations.read; redactar, publicar, recordar y corregir piden attestations.manage; publicar y corregir, además,
/// reautenticación.
/// </summary>
public sealed class PlatformAttestationsControllerTests
{
    [Theory]
    [InlineData(nameof(PlatformAttestationsController.GetCurrent), "current")]
    [InlineData(nameof(PlatformAttestationsController.SignCurrent), "current/sign")]
    public void Own_notice_actions_need_no_permission(string action, string template)
    {
        var method = Method(action);

        Assert.Empty(PermissionsOf(method));
        Assert.Null(method.GetCustomAttribute<RequireRecentAuthenticationAttribute>());
        Assert.Equal(template, method.GetCustomAttribute<HttpMethodAttribute>()!.Template);
    }

    [Theory]
    [InlineData(nameof(PlatformAttestationsController.List))]
    [InlineData(nameof(PlatformAttestationsController.ListNotices))]
    public void Reads_require_attestations_read(string action)
    {
        var method = Method(action);

        Assert.Equal([PlatformPermissions.SecurityAttestationsRead], PermissionsOf(method));
        Assert.Null(method.GetCustomAttribute<RequireRecentAuthenticationAttribute>());
    }

    [Theory]
    [InlineData(nameof(PlatformAttestationsController.DraftNotice), false)]
    [InlineData(nameof(PlatformAttestationsController.PublishNotice), true)]
    [InlineData(nameof(PlatformAttestationsController.Remind), false)]
    [InlineData(nameof(PlatformAttestationsController.CorrectLocation), true)]
    public void Writes_require_attestations_manage(string action, bool reauthentication)
    {
        var method = Method(action);

        Assert.Equal([PlatformPermissions.SecurityAttestationsManage], PermissionsOf(method));
        Assert.Equal(reauthentication, method.GetCustomAttribute<RequireRecentAuthenticationAttribute>() is not null);
    }

    [Fact]
    public void Only_operators_reach_the_controller()
    {
        var actors = typeof(PlatformAttestationsController).GetCustomAttribute<AllowActorTypesAttribute>()!;

        Assert.Equal([ActorType.PlatformAdmin], actors.ActorTypes);
        Assert.Equal(
            "auth/platform/attestations",
            typeof(PlatformAttestationsController).GetCustomAttribute<RouteAttribute>()!.Template
        );
    }

    private static MethodInfo Method(string action) => typeof(PlatformAttestationsController).GetMethod(action)!;

    private static IEnumerable<string> PermissionsOf(MethodInfo method) =>
        method
            .GetCustomAttributes<HasPermissionAttribute>()
            .Select(attribute => attribute.Policy![HasPermissionAttribute.PolicyPrefix.Length..]);
}
