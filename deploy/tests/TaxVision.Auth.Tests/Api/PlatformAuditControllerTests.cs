using System.Reflection;
using BuildingBlocks.ActorTypeAuthorization;
using BuildingBlocks.Authorization;
using BuildingBlocks.Web.ActorTypeAuthorization;
using BuildingBlocks.Web.Security;
using TaxVision.Auth.Api.Controllers;

namespace TaxVision.Auth.Tests.Api;

/// <summary>V2-F2-L03: leer con audit.read; exportar con audit.export y reautenticación.</summary>
public sealed class PlatformAuditControllerTests
{
    [Fact]
    public void List_requires_audit_read()
    {
        var method = typeof(PlatformAuditController).GetMethod(nameof(PlatformAuditController.List))!;

        Assert.Equal([PlatformPermissions.AuditRead], PermissionsOf(method));
    }

    [Fact]
    public void Export_requires_audit_export_and_recent_authentication()
    {
        var method = typeof(PlatformAuditController).GetMethod(nameof(PlatformAuditController.Export))!;

        Assert.Equal([PlatformPermissions.AuditExport], PermissionsOf(method));
        Assert.NotNull(method.GetCustomAttribute<RequireRecentAuthenticationAttribute>());
    }

    [Fact]
    public void Only_operators_reach_the_controller()
    {
        var actors = typeof(PlatformAuditController).GetCustomAttribute<AllowActorTypesAttribute>()!;

        Assert.Equal([ActorType.PlatformAdmin], actors.ActorTypes);
    }

    private static IEnumerable<string> PermissionsOf(MethodInfo method) =>
        method
            .GetCustomAttributes<HasPermissionAttribute>()
            .Select(attribute => attribute.Policy![HasPermissionAttribute.PolicyPrefix.Length..]);
}
