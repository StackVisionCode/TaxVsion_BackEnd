using BuildingBlocks.ActorTypeAuthorization;
using BuildingBlocks.Authorization;
using BuildingBlocks.Common;
using BuildingBlocks.Results;
using BuildingBlocks.Web.ActorTypeAuthorization;
using BuildingBlocks.Web.Platform;
using BuildingBlocks.Web.RateLimiting;
using BuildingBlocks.Web.Results;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.ModelBinding;
using TaxVision.Tasks.Application.Files;
using TaxVision.Tasks.Application.Platform;
using Wolverine;

namespace TaxVision.Tasks.Api.Controllers;

/// <summary>
/// Reposiciones y lecturas de plataforma de Tasks. Solo un PlatformAdmin; nunca un usuario de oficina. Las lecturas
/// devuelven conteos y metadatos, nunca datos de clientes (V2-F5-L06).
/// </summary>
[ApiController]
[AllowActorTypes(ActorType.PlatformAdmin)]
public sealed class TasksAdminController(IMessageBus bus) : ControllerBase
{
    /// <summary>Motivo de la reposición: en el cuerpo, nunca en la URL.</summary>
    public sealed record RedeclareFileSourcesRequest(string? Reason);

    /// <summary>
    /// Re-declara a CloudStorage los archivos de tareas y formularios de una oficina. <c>dryRun=true</c> (por defecto)
    /// solo cuenta. Idempotente.
    /// </summary>
    [HttpPost("tasks/admin/redeclare-file-sources")]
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

    /// <summary>Conteos de tareas y formularios de una oficina.</summary>
    [HttpGet("tasks/admin/tenants/{tenantId:guid}/summary")]
    [HasPermission(PlatformPermissions.TenantsUsageRead)]
    [RateLimit("task.f.read")]
    [ProducesResponseType<TasksTenantSummaryResponse>(StatusCodes.Status200OK)]
    public async Task<IActionResult> GetTenantSummary(Guid tenantId, CancellationToken ct) =>
        Ok(await bus.InvokeAsync<TasksTenantSummaryResponse>(new GetTasksTenantSummaryQuery(tenantId), ct));

    /// <summary>Revelados de respuestas sensibles como metadatos. Lectura sensible: queda en la auditoría de plataforma.</summary>
    [HttpGet("tasks/admin/tenants/{tenantId:guid}/reveal-audit")]
    [HasPermission(PlatformPermissions.TenantsAuditRead)]
    [RateLimit("task.f.read")]
    [ProducesResponseType<PagedResult<FormRevealAuditEntryResponse>>(StatusCodes.Status200OK)]
    [ProducesResponseType<Error>(StatusCodes.Status400BadRequest)]
    public async Task<IActionResult> ListRevealAudit(
        Guid tenantId,
        [FromQuery] int page = 1,
        [FromQuery] int size = 50,
        CancellationToken ct = default
    )
    {
        var result = await bus.InvokeAsync<Result<PagedResult<FormRevealAuditEntryResponse>>>(
            new ListFormRevealAuditQuery(tenantId, page, size, HttpContext.GetPlatformOperatorStamp()),
            ct
        );
        if (result.IsFailure)
            return StatusCode(result.Error.ToHttpStatusCode(), result.Error);
        Response.Headers.CacheControl = "no-store";
        return Ok(result.Value);
    }
}
