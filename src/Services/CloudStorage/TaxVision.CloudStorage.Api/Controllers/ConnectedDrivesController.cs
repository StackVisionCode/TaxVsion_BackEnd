using BuildingBlocks.ActorTypeAuthorization;
using BuildingBlocks.Authorization;
using BuildingBlocks.Results;
using BuildingBlocks.Web.ActorTypeAuthorization;
using BuildingBlocks.Web.Platform;
using BuildingBlocks.Web.RateLimiting;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using TaxVision.CloudStorage.Application.Platform;
using Wolverine;

namespace TaxVision.CloudStorage.Api.Controllers;

/// <summary>
/// Drives que las oficinas han conectado, con su historial. Solo Owner y Administrator de la plataforma. Solo
/// metadatos: la cuenta va enmascarada y nunca hay nombres de archivos, contraseñas ni claves.
/// </summary>
[ApiController]
[Route("storage/admin/connected-drives")]
[Authorize]
[AllowActorTypes(ActorType.PlatformAdmin)]
[HasPermission(PlatformPermissions.StorageProvidersManage)]
public sealed class ConnectedDrivesController(IMessageBus bus) : ControllerBase
{
    /// <param name="from">Drives con algún cambio desde esta fecha (UTC, incluida).</param>
    /// <param name="to">Drives con algún cambio antes de esta fecha (UTC, no incluida).</param>
    [HttpGet]
    [RateLimit("cloudstorage.f.admin_read")]
    [ProducesResponseType<ConnectedDrivesResponse>(StatusCodes.Status200OK)]
    public async Task<IActionResult> List(
        [FromQuery] Guid? tenantId,
        [FromQuery] string? provider,
        [FromQuery] ConnectedDriveSituation? situation,
        [FromQuery] DateTimeOffset? from,
        [FromQuery] DateTimeOffset? to,
        CancellationToken ct,
        [FromQuery] int page = 1,
        [FromQuery] int size = 25
    )
    {
        var result = await bus.InvokeAsync<Result<ConnectedDrivesResponse>>(
            new ListConnectedDrivesQuery(
                new ConnectedDriveFilter(
                    tenantId,
                    string.IsNullOrWhiteSpace(provider) ? null : provider,
                    situation,
                    from?.UtcDateTime,
                    to?.UtcDateTime
                ),
                page,
                size,
                HttpContext.GetPlatformOperatorStamp()
            ),
            ct
        );
        return result.IsSuccess ? Ok(result.Value) : BadRequest(result.Error);
    }

    [HttpGet("{tenantId:guid}/{provider}/history")]
    [RateLimit("cloudstorage.f.admin_read")]
    [ProducesResponseType<ConnectedDriveHistoryResponse>(StatusCodes.Status200OK)]
    [ProducesResponseType<Error>(StatusCodes.Status404NotFound)]
    public async Task<IActionResult> History(Guid tenantId, string provider, CancellationToken ct)
    {
        var result = await bus.InvokeAsync<Result<ConnectedDriveHistoryResponse>>(
            new GetConnectedDriveHistoryQuery(tenantId, provider, HttpContext.GetPlatformOperatorStamp()),
            ct
        );
        if (result.IsSuccess)
            return Ok(result.Value);
        return result.Error == ConnectedDriveErrors.NotFound ? NotFound(result.Error) : BadRequest(result.Error);
    }
}
