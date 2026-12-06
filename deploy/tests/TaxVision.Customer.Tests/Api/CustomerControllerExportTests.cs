using System.Reflection;
using BuildingBlocks.ActorTypeAuthorization;
using BuildingBlocks.Authorization;
using BuildingBlocks.Web.ActorTypeAuthorization;
using BuildingBlocks.Web.RateLimiting;
using Microsoft.AspNetCore.Mvc;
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
}
