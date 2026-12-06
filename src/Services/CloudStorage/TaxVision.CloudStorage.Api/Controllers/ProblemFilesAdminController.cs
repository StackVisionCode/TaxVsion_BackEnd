using BuildingBlocks.ActorTypeAuthorization;
using BuildingBlocks.Authorization;
using BuildingBlocks.Results;
using BuildingBlocks.Web.ActorTypeAuthorization;
using BuildingBlocks.Web.Platform;
using BuildingBlocks.Web.RateLimiting;
using BuildingBlocks.Web.Results;
using BuildingBlocks.Web.Security;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using TaxVision.CloudStorage.Application.Administration;
using Wolverine;

namespace TaxVision.CloudStorage.Api.Controllers;

/// <summary>
/// Archivos con problemas para la consola de plataforma (cross-tenant, solo metadatos): infectados, ScanFailed,
/// escaneos atascados y huérfanos de la zona temporal. Los infectados siguen en cuarentena: sin descarga ni acción.
/// </summary>
[ApiController]
[Route("storage/admin/operations")]
[Authorize]
[AllowActorTypes(ActorType.PlatformAdmin)]
public sealed class ProblemFilesAdminController(IMessageBus bus) : ControllerBase
{
    public sealed record RepairRequest(string? Reason);

    public sealed record PurgeStagingOrphansRequest(string? Reason, IReadOnlyList<Guid>? FileIds);

    /// <summary>Conteos y, con <c>kind</c>, la lista. Sin <c>tenantId</c>, todas las oficinas.</summary>
    [HttpGet("problem-files")]
    [HasPermission(PlatformPermissions.ContentMetadataRead)]
    [RateLimit("cloudstorage.f.admin_read")]
    [ProducesResponseType<ProblemFilesResponse>(StatusCodes.Status200OK)]
    [ProducesResponseType<Error>(StatusCodes.Status400BadRequest)]
    public async Task<IActionResult> List(
        [FromQuery] string? kind,
        [FromQuery] Guid? tenantId,
        [FromQuery] int take = 100,
        CancellationToken ct = default
    )
    {
        var result = await bus.InvokeAsync<Result<ProblemFilesResponse>>(
            new ListProblemFilesQuery(kind, tenantId, take),
            ct
        );
        return result.IsSuccess ? Ok(result.Value) : StatusCode(result.Error.ToHttpStatusCode(), result.Error);
    }

    /// <summary>Reescanea un ScanFailed o un escaneo atascado. Un infectado responde 400 <c>File.Quarantined</c>.</summary>
    [HttpPost("problem-files/{tenantId:guid}/{fileId:guid}/rescan")]
    [HasPermission(PlatformPermissions.OperationsRepair)]
    [RequireRecentAuthentication(Minutes = 10)]
    [RateLimit("cloudstorage.g.legal_manage")]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    [ProducesResponseType<Error>(StatusCodes.Status400BadRequest)]
    public async Task<IActionResult> Rescan(
        Guid tenantId,
        Guid fileId,
        [FromBody] RepairRequest request,
        CancellationToken ct
    )
    {
        if (!User.TryGetUserId(out var actorId))
            return Unauthorized();
        var result = await bus.InvokeAsync<Result>(
            new RescanProblemFileCommand(
                tenantId,
                fileId,
                actorId,
                request.Reason,
                HttpContext.GetPlatformOperatorStamp()
            ),
            ct
        );
        return result.IsSuccess ? NoContent() : StatusCode(result.Error.ToHttpStatusCode(), result.Error);
    }

    /// <summary>Borra los huérfanos de la zona temporal (todos, o los <c>fileIds</c> dados que lo sigan siendo).</summary>
    [HttpPost("staging-orphans/purge")]
    [HasPermission(PlatformPermissions.OperationsRepair)]
    [RequireRecentAuthentication(Minutes = 10)]
    [RateLimit("cloudstorage.g.legal_manage")]
    [ProducesResponseType<StagingOrphansPurgeReport>(StatusCodes.Status200OK)]
    [ProducesResponseType<Error>(StatusCodes.Status400BadRequest)]
    public async Task<IActionResult> PurgeStagingOrphans(
        [FromBody] PurgeStagingOrphansRequest request,
        CancellationToken ct
    )
    {
        var result = await bus.InvokeAsync<Result<StagingOrphansPurgeReport>>(
            new PurgeStagingOrphansCommand(request.Reason, request.FileIds, HttpContext.GetPlatformOperatorStamp()),
            ct
        );
        return result.IsSuccess ? Ok(result.Value) : StatusCode(result.Error.ToHttpStatusCode(), result.Error);
    }
}
