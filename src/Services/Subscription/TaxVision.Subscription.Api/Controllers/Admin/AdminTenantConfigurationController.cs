using BuildingBlocks.ActorTypeAuthorization;
using BuildingBlocks.Authorization;
using BuildingBlocks.Results;
using BuildingBlocks.Web.ActorTypeAuthorization;
using BuildingBlocks.Web.Platform;
using BuildingBlocks.Web.RateLimiting;
using BuildingBlocks.Web.Results;
using BuildingBlocks.Web.Tenancy;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using TaxVision.Subscription.Application.Entitlements.Queries;
using TaxVision.Subscription.Application.Usage.Queries;
using Wolverine;

namespace TaxVision.Subscription.Api.Controllers.Admin;

/// <summary>
/// F11 (COM-012): soporte de plataforma por oficina. La configuración efectiva por capas y el consumo medido. Solo
/// lectura; el <c>tenantId</c> solo viaja en rutas de plataforma.
/// </summary>
[ApiController]
[PlatformTenantRouteGuard]
[Route("admin/subscription/tenants/{tenantId:guid}")]
[Authorize]
[AllowActorTypes(ActorType.PlatformAdmin)]
public sealed class AdminTenantConfigurationController(IMessageBus bus) : ControllerBase
{
    [HttpGet("effective-configuration")]
    [HasPermission(PlatformPermissions.SubscriptionsRead)]
    [RateLimit("subscription.g.admin_manage")]
    [ProducesResponseType<EffectiveConfigurationResponse>(StatusCodes.Status200OK)]
    public async Task<IActionResult> EffectiveConfiguration(Guid tenantId, CancellationToken ct)
    {
        var result = await bus.InvokeAsync<Result<EffectiveConfigurationResponse>>(
            new GetEffectiveConfigurationQuery(tenantId, Operator: HttpContext.GetPlatformOperatorStamp()),
            ct
        );
        return result.IsSuccess ? Ok(result.Value) : StatusCode(result.Error.ToHttpStatusCode(), result.Error);
    }

    /// <summary>El consumo de la oficina con el detalle comercial, el mismo que ve ella con <c>billing.view</c>.</summary>
    [HttpGet("usage")]
    [HasPermission(PlatformPermissions.TenantsUsageRead)]
    [RateLimit("subscription.g.admin_manage")]
    [ProducesResponseType<IReadOnlyList<MyUsageItemResponse>>(StatusCodes.Status200OK)]
    public async Task<IActionResult> Usage(Guid tenantId, CancellationToken ct)
    {
        var result = await bus.InvokeAsync<Result<IReadOnlyList<MyUsageItemResponse>>>(
            new GetMyUsageQuery(tenantId, IncludeCommercialDetail: true),
            ct
        );
        return result.IsSuccess ? Ok(result.Value) : StatusCode(result.Error.ToHttpStatusCode(), result.Error);
    }
}
