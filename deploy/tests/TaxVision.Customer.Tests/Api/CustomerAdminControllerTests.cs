using System.Reflection;
using BuildingBlocks.ActorTypeAuthorization;
using BuildingBlocks.Authorization;
using BuildingBlocks.Web.ActorTypeAuthorization;
using Microsoft.AspNetCore.Mvc;
using TaxVision.Customer.Api.Controllers;

namespace TaxVision.Customer.Tests.Api;

/// <summary>Consola: conteos con usage.read y auditoría de revelados con audit.read; solo operadores.</summary>
public sealed class CustomerAdminControllerTests
{
    [Fact]
    public void Only_platform_admins_reach_it() =>
        Assert.Equal(
            [ActorType.PlatformAdmin],
            typeof(CustomerAdminController).GetCustomAttribute<AllowActorTypesAttribute>()!.ActorTypes
        );

    [Theory]
    [InlineData(nameof(CustomerAdminController.GetSummary), PlatformPermissions.TenantsUsageRead, "summary")]
    [InlineData(nameof(CustomerAdminController.ListRevealAudit), PlatformPermissions.TenantsAuditRead, "reveal-audit")]
    public void Each_read_requires_its_platform_permission(string action, string permission, string template)
    {
        var method = typeof(CustomerAdminController).GetMethod(action)!;

        Assert.Equal(
            [permission],
            method
                .GetCustomAttributes<HasPermissionAttribute>()
                .Select(a => a.Policy![HasPermissionAttribute.PolicyPrefix.Length..])
        );
        Assert.Equal(template, method.GetCustomAttribute<HttpGetAttribute>()!.Template);
        Assert.Equal(
            "customers/admin/tenants/{tenantId:guid}",
            typeof(CustomerAdminController).GetCustomAttribute<RouteAttribute>()!.Template
        );
    }
}
