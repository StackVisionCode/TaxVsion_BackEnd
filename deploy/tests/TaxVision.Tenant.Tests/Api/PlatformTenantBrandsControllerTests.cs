using System.Reflection;
using System.Security.Claims;
using BuildingBlocks.ActorTypeAuthorization;
using BuildingBlocks.Authorization;
using BuildingBlocks.Results;
using BuildingBlocks.Web.ActorTypeAuthorization;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using TaxVision.Tenant.Api.Controllers;
using TaxVision.Tenant.Application.Tenants.Platform;
using TaxVision.Tenant.Tests.TestSupport;

namespace TaxVision.Tenant.Tests.Api;

/// <summary>V2-F5-L04: la marca de una oficina desde la consola, con platform.tenants.branding.manage para escribir.</summary>
public sealed class PlatformTenantBrandsControllerTests
{
    private static readonly string[] Reads =
    [
        nameof(PlatformTenantBrandsController.ListBrands),
        nameof(PlatformTenantBrandsController.GetBrand),
        nameof(PlatformTenantBrandsController.GetEmailBranding),
    ];

    [Fact]
    public void Only_operators_reach_the_controller()
    {
        var actors = typeof(PlatformTenantBrandsController).GetCustomAttribute<AllowActorTypesAttribute>()!;

        Assert.Equal([ActorType.PlatformAdmin], actors.ActorTypes);
    }

    [Fact]
    public void Writes_require_branding_manage_and_reads_tenants_read()
    {
        var actions = typeof(PlatformTenantBrandsController).GetMethods(
            BindingFlags.Public | BindingFlags.Instance | BindingFlags.DeclaredOnly
        );

        Assert.Equal(10, actions.Length);
        Assert.All(
            actions,
            action =>
                Assert.Equal(
                    [
                        Reads.Contains(action.Name)
                            ? PlatformPermissions.TenantsRead
                            : PlatformPermissions.TenantsBrandingManage,
                    ],
                    action
                        .GetCustomAttributes<HasPermissionAttribute>()
                        .Select(attribute => attribute.Policy![HasPermissionAttribute.PolicyPrefix.Length..])
                )
        );
    }

    [Fact]
    public async Task Unknown_or_platform_office_is_not_found_and_nothing_is_written()
    {
        var invoked = new List<object>();
        var bus = new RecordingMessageBus
        {
            InvokeHandler = message =>
            {
                invoked.Add(message);
                return Task.FromResult<object?>(Result.Failure<PlatformTenantDetail>(PlatformTenantErrors.NotFound));
            },
        };
        var controller = new PlatformTenantBrandsController(bus)
        {
            ControllerContext = new ControllerContext
            {
                HttpContext = new DefaultHttpContext
                {
                    User = new ClaimsPrincipal(
                        new ClaimsIdentity(
                            [new Claim("sub", Guid.NewGuid().ToString()), new Claim("actor_type", "PlatformAdmin")],
                            "Bearer"
                        )
                    ),
                },
            },
        };

        var result = await controller.ResetSurface(Guid.NewGuid(), "Crm", CancellationToken.None);

        Assert.Equal(404, Assert.IsType<ObjectResult>(result).StatusCode);
        Assert.IsType<GetPlatformTenantQuery>(Assert.Single(invoked));
    }
}
