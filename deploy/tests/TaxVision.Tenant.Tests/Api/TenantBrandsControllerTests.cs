using System.Security.Claims;
using BuildingBlocks.Results;
using BuildingBlocks.Tenancy;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using TaxVision.Tenant.Api.Controllers;
using TaxVision.Tenant.Application.Brands;
using TaxVision.Tenant.Application.Brands.Queries;
using TaxVision.Tenant.Tests.TestSupport;

namespace TaxVision.Tenant.Tests.Api;

/// <summary>
/// V2-F5-L04: las rutas de oficina de la marca solo operan sobre la oficina del token, también para un operador. La
/// marca de otra oficina se edita por platform/tenants/{tenantId}/brands.
/// </summary>
public sealed class TenantBrandsControllerTests
{
    [Fact]
    public async Task Office_route_rejects_foreign_tenant_for_operator()
    {
        var bus = new RecordingMessageBus();
        var brands = new TenantBrandsController(bus) { ControllerContext = ContextFor(PlatformTenant.Id) };
        var emailBranding = new OfficeEmailBrandingController(bus)
        {
            ControllerContext = ContextFor(PlatformTenant.Id),
        };
        var foreignTenant = Guid.NewGuid();

        Assert.IsType<ForbidResult>(await brands.List(foreignTenant, CancellationToken.None));
        Assert.IsType<ForbidResult>(await brands.ResetSurface(foreignTenant, "Crm", CancellationToken.None));
        Assert.IsType<ForbidResult>(await emailBranding.Get(foreignTenant, CancellationToken.None));
        Assert.IsType<ForbidResult>(await emailBranding.Reset(foreignTenant, CancellationToken.None));
        Assert.Empty(bus.Published);
    }

    [Fact]
    public async Task Office_route_serves_the_own_tenant()
    {
        var ownTenant = Guid.NewGuid();
        var bus = new RecordingMessageBus
        {
            InvokeHandler = message =>
                Task.FromResult<object?>(
                    message is GetTenantBrandsQuery ? Result.Success(new TenantBrandsResponse([])) : null
                ),
        };
        var brands = new TenantBrandsController(bus) { ControllerContext = ContextFor(ownTenant, "TenantAdmin") };

        Assert.IsType<OkObjectResult>(await brands.List(ownTenant, CancellationToken.None));
    }

    private static ControllerContext ContextFor(Guid tokenTenantId, string actorType = "PlatformAdmin") =>
        new()
        {
            HttpContext = new DefaultHttpContext
            {
                User = new ClaimsPrincipal(
                    new ClaimsIdentity(
                        [
                            new Claim("sub", Guid.NewGuid().ToString()),
                            new Claim("tenant_id", tokenTenantId.ToString()),
                            new Claim("actor_type", actorType),
                        ],
                        "Bearer"
                    )
                ),
            },
        };
}
