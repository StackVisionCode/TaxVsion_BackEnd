using BuildingBlocks.ActorTypeAuthorization;
using BuildingBlocks.Authorization;
using BuildingBlocks.Results;
using BuildingBlocks.Web.ActorTypeAuthorization;
using BuildingBlocks.Web.Platform;
using BuildingBlocks.Web.RateLimiting;
using BuildingBlocks.Web.Results;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using TaxVision.Subscription.Application.Entitlements.Queries;
using Wolverine;

namespace TaxVision.Subscription.Api.Controllers.Admin;

/// <summary>F11: excepciones de todas las oficinas. Hoy solo el listado de las que no vencen nunca.</summary>
[ApiController]
[Route("admin/subscription/overrides")]
[Authorize]
[AllowActorTypes(ActorType.PlatformAdmin)]
public sealed class AdminOverridesController(IMessageBus bus) : ControllerBase
{
    [HttpGet]
    [HasPermission(PlatformPermissions.SubscriptionsRead)]
    [RateLimit("subscription.g.admin_manage")]
    [ProducesResponseType<IReadOnlyList<OverrideWithoutExpiryResponse>>(StatusCodes.Status200OK)]
    public async Task<IActionResult> List(
        [FromQuery] bool withoutExpiry = true,
        [FromQuery] int take = 200,
        CancellationToken ct = default
    )
    {
        if (!withoutExpiry)
            return BadRequest(new Error("Overrides.FilterRequired", "Only withoutExpiry=true is supported."));

        var result = await bus.InvokeAsync<Result<IReadOnlyList<OverrideWithoutExpiryResponse>>>(
            new GetOverridesWithoutExpiryQuery(take, Operator: HttpContext.GetPlatformOperatorStamp()),
            ct
        );
        return result.IsSuccess ? Ok(result.Value) : StatusCode(result.Error.ToHttpStatusCode(), result.Error);
    }
}
