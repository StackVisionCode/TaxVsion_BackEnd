using BuildingBlocks.ActorTypeAuthorization;
using BuildingBlocks.Authorization;
using BuildingBlocks.Results;
using BuildingBlocks.Web.ActorTypeAuthorization;
using BuildingBlocks.Web.Platform;
using BuildingBlocks.Web.RateLimiting;
using BuildingBlocks.Web.Results;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using TaxVision.Mobile.Api.Requests;
using TaxVision.Mobile.Application.Access.Policy;
using TaxVision.Mobile.Domain.Access;
using Wolverine;

namespace TaxVision.Mobile.Api.Controllers;

/// <summary>
/// Interruptor del acceso a la app del cliente (Off, Measure, Enforce). Solo PlatformAdmin; quien cambia sale del JWT.
/// Bajo /mobile: el Gateway solo enruta ese prefijo.
/// </summary>
[ApiController]
[Authorize]
[Route("mobile/platform/application-access-policy")]
[AllowActorTypes(ActorType.PlatformAdmin)]
public sealed class MobileAppAccessPolicyController(IMessageBus bus) : ControllerBase
{
    private const int DefaultHistory = 50;

    [HttpGet]
    [HasPermission(PlatformPermissions.ConfigRead)]
    [RateLimit("mobile.f.trip_read")]
    [ProducesResponseType<MobileAppAccessPolicyResponse>(StatusCodes.Status200OK)]
    public async Task<IActionResult> Get(CancellationToken ct) =>
        Ok(await bus.InvokeAsync<MobileAppAccessPolicyResponse>(new GetMobileAppAccessPolicyQuery(), ct));

    [HttpGet("history")]
    [HasPermission(PlatformPermissions.ConfigRead)]
    [RateLimit("mobile.f.trip_read")]
    [ProducesResponseType<IReadOnlyList<MobileAppAccessPolicyChangeItem>>(StatusCodes.Status200OK)]
    public async Task<IActionResult> History([FromQuery] int take, CancellationToken ct) =>
        Ok(
            await bus.InvokeAsync<IReadOnlyList<MobileAppAccessPolicyChangeItem>>(
                new ListMobileAppAccessPolicyChangesQuery(take > 0 ? take : DefaultHistory),
                ct
            )
        );

    [HttpPut]
    [HasPermission(PlatformPermissions.ApplicationsAccessManage)]
    [RateLimit("mobile.g.trip_write")]
    [ProducesResponseType<MobileAppAccessPolicyResponse>(StatusCodes.Status200OK)]
    [ProducesResponseType<Error>(StatusCodes.Status400BadRequest)]
    public async Task<IActionResult> Change(ChangeMobileAppAccessPolicyRequest request, CancellationToken ct)
    {
        if (!User.TryGetUserId(out var actorUserId))
            return Unauthorized();
        if (!Enum.TryParse<MobileAppAccessMode>(request.Mode, ignoreCase: true, out var mode) || !Enum.IsDefined(mode))
            return BadRequest(
                new Error("MobileAppAccessPolicy.InvalidMode", "The mode must be Off, Measure or Enforce.")
            );

        var result = await bus.InvokeAsync<Result<MobileAppAccessPolicyResponse>>(
            new ChangeMobileAppAccessPolicyCommand(
                request.Reason,
                actorUserId,
                mode,
                HttpContext.GetPlatformOperatorStamp()
            ),
            ct
        );
        return result.IsSuccess ? Ok(result.Value) : StatusCode(result.Error.ToHttpStatusCode(), result.Error);
    }
}
