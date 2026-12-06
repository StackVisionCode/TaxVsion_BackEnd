using BuildingBlocks.ActorTypeAuthorization;
using BuildingBlocks.Authorization;
using BuildingBlocks.Common;
using BuildingBlocks.Results;
using BuildingBlocks.Web.ActorTypeAuthorization;
using BuildingBlocks.Web.Platform;
using BuildingBlocks.Web.RateLimiting;
using BuildingBlocks.Web.Results;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using TaxVision.Auth.Application.Platform.Security;
using Wolverine;

namespace TaxVision.Auth.Api.Controllers;

/// <summary>
/// V2-F5-L07: sesiones vivas y eventos de seguridad de todas las oficinas o de una (<c>tenantId</c>), para el equipo
/// de Seguridad. IP siempre enmascarada; lecturas sensibles auditadas.
/// </summary>
[ApiController]
[Route("auth/platform/security")]
[Authorize]
[AllowActorTypes(ActorType.PlatformAdmin)]
public sealed class PlatformSecurityController(IMessageBus bus) : ControllerBase
{
    [HttpGet("sessions")]
    [HasPermission(PlatformPermissions.SecuritySessionsRead)]
    [RateLimit("auth.f.user_read")]
    [ProducesResponseType<PagedResult<PlatformSessionResponse>>(StatusCodes.Status200OK)]
    [ProducesResponseType<Error>(StatusCodes.Status400BadRequest)]
    public async Task<IActionResult> Sessions(
        [FromQuery] Guid? tenantId,
        [FromQuery] Guid? userId,
        CancellationToken ct,
        [FromQuery] int page = 1,
        [FromQuery] int size = 50
    ) =>
        Reply(
            await bus.InvokeAsync<Result<PagedResult<PlatformSessionResponse>>>(
                new ListPlatformSessionsQuery(tenantId, userId, page, size, HttpContext.GetPlatformOperatorStamp()),
                ct
            )
        );

    [HttpGet("events")]
    [HasPermission(PlatformPermissions.SecurityEventsRead)]
    [RateLimit("auth.f.user_read")]
    [ProducesResponseType<PagedResult<PlatformSecurityEventResponse>>(StatusCodes.Status200OK)]
    [ProducesResponseType<Error>(StatusCodes.Status400BadRequest)]
    public async Task<IActionResult> Events(
        [FromQuery] Guid? tenantId,
        [FromQuery] string? action,
        [FromQuery] DateTime? fromUtc,
        [FromQuery] DateTime? toUtc,
        CancellationToken ct,
        [FromQuery] int page = 1,
        [FromQuery] int size = 50
    ) =>
        Reply(
            await bus.InvokeAsync<Result<PagedResult<PlatformSecurityEventResponse>>>(
                new ListPlatformSecurityEventsQuery(
                    tenantId,
                    action,
                    fromUtc,
                    toUtc,
                    page,
                    size,
                    HttpContext.GetPlatformOperatorStamp()
                ),
                ct
            )
        );

    private IActionResult Reply<T>(Result<T> result) =>
        result.IsSuccess ? Ok(result.Value) : StatusCode(result.Error.ToHttpStatusCode(), result.Error);
}
