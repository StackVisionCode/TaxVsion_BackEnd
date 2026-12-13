using BuildingBlocks.ActorTypeAuthorization;
using BuildingBlocks.Authorization;
using BuildingBlocks.Results;
using BuildingBlocks.Web.ActorTypeAuthorization;
using BuildingBlocks.Web.Platform;
using BuildingBlocks.Web.RateLimiting;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using TaxVision.Auth.Application.Platform.Offices;
using Wolverine;

namespace TaxVision.Auth.Api.Controllers;

/// <summary>Nombre y puesto del personal por id, para listas de la consola que cruzan oficinas. Sin correo.</summary>
[ApiController]
[Route("auth/platform/members")]
[Authorize]
[AllowActorTypes(ActorType.PlatformAdmin)]
[HasPermission(PlatformPermissions.TenantsUsersRead)]
public sealed class PlatformMemberNamesController(IMessageBus bus) : ControllerBase
{
    [HttpGet("names")]
    [RateLimit("auth.f.user_read")]
    [ProducesResponseType<IReadOnlyList<PlatformMemberNameResponse>>(StatusCodes.Status200OK)]
    [ProducesResponseType<Error>(StatusCodes.Status400BadRequest)]
    public async Task<IActionResult> Names([FromQuery] Guid[] userIds, CancellationToken ct)
    {
        var result = await bus.InvokeAsync<Result<IReadOnlyList<PlatformMemberNameResponse>>>(
            new GetMemberNamesQuery(userIds, HttpContext.GetPlatformOperatorStamp()),
            ct
        );
        return result.IsSuccess ? Ok(result.Value) : BadRequest(result.Error);
    }
}
