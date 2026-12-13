using System.Reflection;
using BuildingBlocks.ActorTypeAuthorization;
using BuildingBlocks.Authorization;
using BuildingBlocks.Web.ActorTypeAuthorization;
using BuildingBlocks.Web.RateLimiting;
using BuildingBlocks.Web.Security;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;
using TaxVision.Customer.Api.Controllers;

namespace TaxVision.Customer.Tests.Api;

/// <summary>POST /customers/export: solo el TenantAdmin con customers.directory.export; el operador nunca.</summary>
public sealed class CustomerControllerExportTests
{
    private static readonly MethodInfo Export = typeof(CustomerController).GetMethod(
        nameof(CustomerController.ExportDirectory)
    )!;

    [Fact]
    public void Export_requires_directory_export_and_tenant_admin()
    {
        Assert.Equal([ActorType.TenantAdmin], Export.GetCustomAttribute<AllowActorTypesAttribute>()!.ActorTypes);
        Assert.Equal(
            [CustomersPermissions.DirectoryExport],
            Export
                .GetCustomAttributes<HasPermissionAttribute>()
                .Select(a => a.Policy![HasPermissionAttribute.PolicyPrefix.Length..])
        );
        Assert.Equal("export", Export.GetCustomAttribute<HttpPostAttribute>()!.Template);
    }

    [Fact]
    public void Operator_is_rejected() => Assert.NotNull(Export.GetCustomAttribute<DenyPlatformAdminAttribute>());

    [Fact]
    public void Export_has_its_own_rate_limit() =>
        Assert.Equal("customer.n.directory_export", Export.GetCustomAttribute<RateLimitAttribute>()!.PolicyName);

    // CP-08 (D-45): el número fiscal completo exige además confirmar la identidad hace poco.
    [Fact]
    public void Full_tax_ids_need_a_tenant_admin_who_just_confirmed_their_identity()
    {
        var action = typeof(CustomerController).GetMethod(nameof(CustomerController.ExportFullTaxIds))!;

        Assert.Equal("export/full-tax-ids", action.GetCustomAttribute<HttpPostAttribute>()!.Template);
        Assert.Equal([ActorType.TenantAdmin], action.GetCustomAttribute<AllowActorTypesAttribute>()!.ActorTypes);
        Assert.NotNull(action.GetCustomAttribute<RequireRecentAuthenticationAttribute>());
        Assert.Empty(action.GetCustomAttribute<RequireRecentAuthenticationAttribute>()!.ActorTypes);
        Assert.NotNull(action.GetCustomAttribute<DenyPlatformAdminAttribute>());
        Assert.Equal(
            [CustomersPermissions.DirectoryExport],
            action
                .GetCustomAttributes<HasPermissionAttribute>()
                .Select(a => a.Policy![HasPermissionAttribute.PolicyPrefix.Length..])
        );
        Assert.Equal("customer.n.directory_export", action.GetCustomAttribute<RateLimitAttribute>()!.PolicyName);
    }

    [Fact]
    public void The_full_tax_id_download_is_anonymous_and_limited_by_ip()
    {
        var controller = typeof(FullTaxIdExportDownloadController);
        var action = controller.GetMethod(nameof(FullTaxIdExportDownloadController.Download))!;

        Assert.NotNull(controller.GetCustomAttribute<AllowAnonymousAttribute>());
        Assert.Equal("customers/exports/directory", controller.GetCustomAttribute<RouteAttribute>()!.Template);
        Assert.Equal(
            FullTaxIdExportDownloadController.RateLimitPolicy,
            action.GetCustomAttribute<EnableRateLimitingAttribute>()!.PolicyName
        );
        Assert.NotNull(action.GetCustomAttribute<RateLimitExemptAttribute>());
    }
}
