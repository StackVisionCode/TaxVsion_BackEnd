using System.Reflection;
using System.Security.Claims;
using BuildingBlocks.ActorTypeAuthorization;
using BuildingBlocks.Authorization;
using BuildingBlocks.Web.ActorTypeAuthorization;
using BuildingBlocks.Web.Security;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using TaxVision.Tenant.Api.Controllers;
using TaxVision.Tenant.Domain.Enums;
using TaxVision.Tenant.Tests.TestSupport;

namespace TaxVision.Tenant.Tests.Api;

/// <summary>V2-F5-L01: rutas de plataforma de oficinas, cada una con su permiso platform.tenants.*.</summary>
public sealed class PlatformTenantsControllerTests
{
    [Fact]
    public void Only_operators_reach_the_controller()
    {
        var actors = typeof(PlatformTenantsController).GetCustomAttribute<AllowActorTypesAttribute>()!;

        Assert.Equal([ActorType.PlatformAdmin], actors.ActorTypes);
    }

    [Fact]
    public void Status_change_requires_status_manage_and_recent_authentication()
    {
        var method = Action(nameof(PlatformTenantsController.ChangeStatus));

        Assert.Equal([PlatformPermissions.TenantsStatusManage], PermissionsOf(method));
        Assert.NotNull(method.GetCustomAttribute<RequireRecentAuthenticationAttribute>());
    }

    // V2-F5-L09: cerrar exige su permiso y reautenticación; posponer la purga, el de retención.
    [Fact]
    public void Close_requires_tenants_close_and_recent_authentication()
    {
        var method = Action(nameof(PlatformTenantsController.Close));

        Assert.Equal([PlatformPermissions.TenantsClose], PermissionsOf(method));
        Assert.NotNull(method.GetCustomAttribute<RequireRecentAuthenticationAttribute>());
    }

    [Theory]
    [InlineData(nameof(PlatformTenantsController.PostponePurge), PlatformPermissions.TenantsRetentionManage)]
    [InlineData(nameof(PlatformTenantsController.PurgeReport), PlatformPermissions.TenantsRead)]
    public void Retention_actions_require_their_permission(string action, string permission)
    {
        Assert.Equal([permission], PermissionsOf(Action(action)));
    }

    [Fact]
    public void Status_history_requires_tenants_read()
    {
        var method = Action(nameof(PlatformTenantsController.StatusHistory));

        Assert.Equal([PlatformPermissions.TenantsRead], PermissionsOf(method));
    }

    // V2-F5-L03: directorio con platform.tenants.read; exportación con platform.tenants.export.
    [Theory]
    [InlineData(nameof(PlatformTenantsController.List), PlatformPermissions.TenantsRead)]
    [InlineData(nameof(PlatformTenantsController.Export), PlatformPermissions.TenantsExport)]
    // V2-F5-L04: ficha con platform.tenants.read; perfil con platform.tenants.profile.read.
    [InlineData(nameof(PlatformTenantsController.Get), PlatformPermissions.TenantsRead)]
    [InlineData(nameof(PlatformTenantsController.Profile), PlatformPermissions.TenantsProfileRead)]
    // V2-F6-L08: oficinas por estado y altas por mes con platform.metrics.commercial.read.
    [InlineData(nameof(PlatformTenantsController.Metrics), PlatformPermissions.MetricsCommercialRead)]
    public void Directory_actions_require_their_permission(string action, string permission)
    {
        Assert.Equal([permission], PermissionsOf(Action(action)));
    }

    // El alta directa de un operador exige platform.tenants.create; el ticket de registro no tiene actor y sigue igual.
    [Fact]
    public void Direct_creation_requires_tenants_create_for_operators()
    {
        var method = typeof(TenantController).GetMethod(nameof(TenantController.Create))!;

        var rule = Assert.Single(method.GetCustomAttributes<HasPermissionForActorAttribute>());
        Assert.Equal(ActorType.PlatformAdmin, rule.ActorType);
        Assert.Equal(PlatformPermissions.TenantsCreate, rule.Permission);
    }

    // Cerrar una oficina tiene su propio flujo con retención (V2-F5-L09).
    [Fact]
    public async Task Status_change_rejects_closing()
    {
        var bus = new RecordingMessageBus();
        var controller = ControllerFor(bus);

        var result = await controller.ChangeStatus(
            Guid.NewGuid(),
            new PlatformTenantsController.ChangeStatusRequest(
                EnumTenantStatus.TenantStatus.Closed,
                "Office asked to close permanently.",
                null,
                null,
                3
            ),
            CancellationToken.None
        );

        var badRequest = Assert.IsType<BadRequestObjectResult>(result);
        Assert.Equal(400, badRequest.StatusCode);
        Assert.Empty(bus.Published);
    }

    private static PlatformTenantsController ControllerFor(RecordingMessageBus bus) =>
        new(bus)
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

    private static MethodInfo Action(string name) =>
        typeof(PlatformTenantsController).GetMethods().Single(m => m.Name == name);

    private static IEnumerable<string> PermissionsOf(MethodInfo method) =>
        method
            .GetCustomAttributes<HasPermissionAttribute>()
            .Select(attribute => attribute.Policy![HasPermissionAttribute.PolicyPrefix.Length..]);
}
