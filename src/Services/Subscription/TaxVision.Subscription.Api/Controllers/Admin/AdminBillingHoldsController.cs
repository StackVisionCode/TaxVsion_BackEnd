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
using Wolverine;

namespace TaxVision.Subscription.Api.Controllers.Admin;

/// <summary>
/// Oficinas con el cobro retenido porque la plataforma las suspendió o cerró. Solo lectura y solo PlatformAdmin.
/// </summary>
[ApiController]
[Route("admin/subscription")]
[Authorize]
[AllowActorTypes(ActorType.PlatformAdmin)]
public sealed class AdminBillingHoldsController(IMessageBus bus) : ControllerBase
{
    [HttpGet("billing-holds")]
    [HasPermission(PlatformPermissions.SubscriptionsRead)]
    [RateLimit("subscription.f.admin_read")]
    [ProducesResponseType<PagedResult<BillingHoldResponse>>(StatusCodes.Status200OK)]
    public async Task<IActionResult> GetBillingHolds(
        [FromQuery] int page = 1,
        [FromQuery] int pageSize = 20,
        CancellationToken ct = default
    )
    {
        var result = await bus.InvokeAsync<Result<PagedResult<BillingHoldResponse>>>(
            new GetBillingHoldsQuery(page, pageSize),
            ct
        );

        return result.IsSuccess ? Ok(result.Value) : StatusCode(result.Error.ToHttpStatusCode(), result.Error);
    }
}
