using BuildingBlocks.ActorTypeAuthorization;
using BuildingBlocks.Authorization;
using BuildingBlocks.Common;
using BuildingBlocks.Results;
using BuildingBlocks.Web.ActorTypeAuthorization;
using BuildingBlocks.Web.RateLimiting;
using BuildingBlocks.Web.Results;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using TaxVision.Subscription.Application.Admin.Queries;
using TaxVision.Subscription.Application.Quotas;
using Wolverine;

namespace TaxVision.Subscription.Api.Controllers.Admin;

/// <summary>
/// V2-F6-L19 — consumo global por clave de cupo: oficinas cuyo consumo llega al umbral de su tope efectivo. Solo
/// lectura; sin datos de los clientes de las oficinas.
/// </summary>
[ApiController]
[Route("admin/subscription/usage")]
[Authorize]
[AllowActorTypes(ActorType.PlatformAdmin)]
public sealed class AdminUsageController(IMessageBus bus) : ControllerBase
{
    // V2-F8-L11: totales por clave medida y ranking de oficinas de una clave.
    [HttpGet]
    [HasPermission(PlatformPermissions.UsageGlobalRead)]
    [RateLimit("subscription.f.admin_read")]
    [ProducesResponseType<GlobalUsageResponse>(StatusCodes.Status200OK)]
    public async Task<IActionResult> Global(
        [FromQuery] string? key = null,
        [FromQuery] int page = 1,
        [FromQuery] int pageSize = AdminPaging.DefaultPageSize,
        CancellationToken ct = default
    )
    {
        var result = await bus.InvokeAsync<Result<GlobalUsageResponse>>(
            new GetGlobalUsageQuery(key, page, pageSize),
            ct
        );
        if (result.IsSuccess)
            return Ok(result.Value);
        return result.Error.Code == "Usage.UnknownKey"
            ? BadRequest(result.Error)
            : StatusCode(result.Error.ToHttpStatusCode(), result.Error);
    }

    [HttpGet("near-limit")]
    [HasPermission(PlatformPermissions.UsageGlobalRead)]
    [RateLimit("subscription.f.admin_read")]
    [ProducesResponseType<PagedResult<TenantNearQuotaLimitResponse>>(StatusCodes.Status200OK)]
    public async Task<IActionResult> NearLimit(
        [FromQuery] string key,
        [FromQuery] int thresholdPct = 80,
        [FromQuery] int page = 1,
        [FromQuery] int pageSize = AdminPaging.DefaultPageSize,
        CancellationToken ct = default
    )
    {
        var result = await bus.InvokeAsync<Result<PagedResult<TenantNearQuotaLimitResponse>>>(
            new ListTenantsNearQuotaLimitQuery(key, thresholdPct, page, pageSize),
            ct
        );
        if (result.IsSuccess)
            return Ok(result.Value);
        return result.Error.Code is "Quota.KeyNotSellable" or "Quota.InvalidThreshold"
            ? BadRequest(result.Error)
            : StatusCode(result.Error.ToHttpStatusCode(), result.Error);
    }
}
