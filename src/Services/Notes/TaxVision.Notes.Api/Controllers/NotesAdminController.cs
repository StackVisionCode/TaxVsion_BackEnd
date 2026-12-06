using BuildingBlocks.ActorTypeAuthorization;
using BuildingBlocks.Authorization;
using BuildingBlocks.Results;
using BuildingBlocks.Web.ActorTypeAuthorization;
using BuildingBlocks.Web.Platform;
using BuildingBlocks.Web.RateLimiting;
using BuildingBlocks.Web.Results;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.ModelBinding;
using TaxVision.Notes.Application.Notes.Abstractions;
using TaxVision.Notes.Application.Notes.Commands;
using Wolverine;

namespace TaxVision.Notes.Api.Controllers;

/// <summary>Reposiciones de plataforma de Notes. Solo un PlatformAdmin; nunca un usuario de oficina.</summary>
[ApiController]
[Authorize]
[AllowActorTypes(ActorType.PlatformAdmin)]
public sealed class NotesAdminController(IMessageBus bus) : ControllerBase
{
    /// <summary>Motivo de la reposición: en el cuerpo, nunca en la URL.</summary>
    public sealed record RedeclareFileSourcesRequest(string? Reason);

    /// <summary>
    /// Re-declara a CloudStorage los adjuntos de las notas de una oficina. <c>dryRun=true</c> (por defecto) solo
    /// cuenta. Idempotente.
    /// </summary>
    [HttpPost("notes/admin/redeclare-file-sources")]
    [HasPermission(PlatformPermissions.OperationsRepair)]
    [RateLimitExempt("Reposición de plataforma (PlatformAdmin), una corrida por oficina.")]
    [ProducesResponseType<RedeclareFileSourcesReport>(StatusCodes.Status200OK)]
    [ProducesResponseType<Error>(StatusCodes.Status400BadRequest)]
    public async Task<IActionResult> RedeclareFileSources(
        [FromQuery] Guid tenantId,
        [FromBody(EmptyBodyBehavior = EmptyBodyBehavior.Allow)] RedeclareFileSourcesRequest? request,
        [FromQuery] bool dryRun = true,
        CancellationToken ct = default
    )
    {
        var result = await bus.InvokeAsync<Result<RedeclareFileSourcesReport>>(
            new RedeclareFileSourcesCommand(
                tenantId,
                dryRun,
                request?.Reason ?? "",
                Operator: HttpContext.GetPlatformOperatorStamp()
            ),
            ct
        );
        return result.IsSuccess ? Ok(result.Value) : StatusCode(result.Error.ToHttpStatusCode(), result.Error);
    }
}
