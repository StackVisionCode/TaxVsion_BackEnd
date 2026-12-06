using System.Reflection;
using BuildingBlocks.ActorTypeAuthorization;
using BuildingBlocks.Authorization;
using BuildingBlocks.Web.ActorTypeAuthorization;
using BuildingBlocks.Web.Security;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Routing;
using TaxVision.Auth.Api.Controllers;
using TaxVision.Auth.Domain.Roles;

namespace TaxVision.Auth.Tests.Api;

/// <summary>
/// V2-F3-L07: lista, detalle y exportación piden incidents.read (la exportación, además, reautenticación); las
/// escrituras piden incidents.manage, con reautenticación en alcance, avisos y cierre. El Auditor lee y no escribe.
/// </summary>
public sealed class PlatformSecurityIncidentsControllerTests
{
    [Theory]
    [InlineData(nameof(PlatformSecurityIncidentsController.List), false)]
    [InlineData(nameof(PlatformSecurityIncidentsController.Get), false)]
    [InlineData(nameof(PlatformSecurityIncidentsController.Export), true)]
    public void Reads_require_incidents_read(string action, bool reauthentication)
    {
        var method = Method(action);

        Assert.Equal([PlatformPermissions.SecurityIncidentsRead], PermissionsOf(method));
        Assert.Equal(reauthentication, method.GetCustomAttribute<RequireRecentAuthenticationAttribute>() is not null);
    }

    [Theory]
    [InlineData(nameof(PlatformSecurityIncidentsController.Record), false)]
    [InlineData(nameof(PlatformSecurityIncidentsController.UpdateScope), true)]
    [InlineData(nameof(PlatformSecurityIncidentsController.ChangeStatus), false)]
    [InlineData(nameof(PlatformSecurityIncidentsController.RequestOfficeNotices), true)]
    [InlineData(nameof(PlatformSecurityIncidentsController.RecordNotice), true)]
    [InlineData(nameof(PlatformSecurityIncidentsController.Close), true)]
    public void Writes_require_incidents_manage(string action, bool reauthentication)
    {
        var method = Method(action);

        Assert.Equal([PlatformPermissions.SecurityIncidentsManage], PermissionsOf(method));
        Assert.Equal(reauthentication, method.GetCustomAttribute<RequireRecentAuthenticationAttribute>() is not null);
    }

    [Theory]
    [InlineData(nameof(PlatformSecurityIncidentsController.List), "GET", null)]
    [InlineData(nameof(PlatformSecurityIncidentsController.Get), "GET", "{incidentId:guid}")]
    [InlineData(nameof(PlatformSecurityIncidentsController.Record), "POST", null)]
    [InlineData(nameof(PlatformSecurityIncidentsController.UpdateScope), "PUT", "{incidentId:guid}/scope")]
    [InlineData(nameof(PlatformSecurityIncidentsController.ChangeStatus), "POST", "{incidentId:guid}/status")]
    [InlineData(
        nameof(PlatformSecurityIncidentsController.RequestOfficeNotices),
        "POST",
        "{incidentId:guid}/office-notices"
    )]
    [InlineData(nameof(PlatformSecurityIncidentsController.RecordNotice), "POST", "{incidentId:guid}/notices")]
    [InlineData(nameof(PlatformSecurityIncidentsController.Close), "POST", "{incidentId:guid}/close")]
    [InlineData(nameof(PlatformSecurityIncidentsController.Export), "POST", "{incidentId:guid}/export")]
    public void Routes_match_the_plan(string action, string verb, string? template)
    {
        var http = Method(action).GetCustomAttribute<HttpMethodAttribute>()!;

        Assert.Equal([verb], http.HttpMethods);
        Assert.Equal(template, http.Template);
    }

    [Fact]
    public void Only_operators_reach_the_controller()
    {
        var actors = typeof(PlatformSecurityIncidentsController).GetCustomAttribute<AllowActorTypesAttribute>()!;

        Assert.Equal([ActorType.PlatformAdmin], actors.ActorTypes);
        Assert.Equal(
            "auth/platform/security-incidents",
            typeof(PlatformSecurityIncidentsController).GetCustomAttribute<RouteAttribute>()!.Template
        );
    }

    [Fact]
    public void The_auditor_reads_but_does_not_write()
    {
        Assert.Contains(PlatformPermissions.SecurityIncidentsRead, PlatformRoleTemplates.Auditor.PermissionCodes);
        Assert.DoesNotContain(
            PlatformPermissions.SecurityIncidentsManage,
            PlatformRoleTemplates.Auditor.PermissionCodes
        );
        Assert.Contains(PlatformPermissions.SecurityIncidentsManage, PlatformRoleTemplates.Security.PermissionCodes);
    }

    private static MethodInfo Method(string action) => typeof(PlatformSecurityIncidentsController).GetMethod(action)!;

    private static IEnumerable<string> PermissionsOf(MethodInfo method) =>
        method
            .GetCustomAttributes<HasPermissionAttribute>()
            .Select(attribute => attribute.Policy![HasPermissionAttribute.PolicyPrefix.Length..]);
}
