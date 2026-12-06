using BuildingBlocks.ActorTypeAuthorization;
using BuildingBlocks.Authorization;
using BuildingBlocks.Results;
using BuildingBlocks.Web.ActorTypeAuthorization;
using BuildingBlocks.Web.RateLimiting;
using BuildingBlocks.Web.Results;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using TaxVision.Subscription.Application.Admin.Queries;
using Wolverine;

namespace TaxVision.Subscription.Api.Controllers.Admin;

/// <summary>
/// V2-F6-L08 — métricas comerciales: suscripciones por estado y plan, movimientos por mes y MRR/ARR contratado con
/// la fórmula única. Solo lectura y sin datos de clientes.
/// </summary>
[ApiController]
[Route("admin/subscription/metrics")]
[Authorize]
[AllowActorTypes(ActorType.PlatformAdmin)]
public sealed class CommercialMetricsAdminController(IMessageBus bus) : ControllerBase
{
    [HttpGet("commercial")]
    [HasPermission(PlatformPermissions.MetricsCommercialRead)]
    [RateLimit("subscription.f.admin_read")]
    [ProducesResponseType<CommercialMetricsResponse>(StatusCodes.Status200OK)]
    public async Task<IActionResult> Get([FromQuery] int months = 12, CancellationToken ct = default)
    {
        var result = await bus.InvokeAsync<Result<CommercialMetricsResponse>>(
            new GetCommercialMetricsQuery(months),
            ct
        );
        if (result.IsSuccess)
            return Ok(result.Value);
        return result.Error.Code == "Metrics.InvalidWindow"
            ? BadRequest(result.Error)
            : StatusCode(result.Error.ToHttpStatusCode(), result.Error);
    }
}
