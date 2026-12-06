using BuildingBlocks.ActorTypeAuthorization;
using BuildingBlocks.Authorization;
using BuildingBlocks.Results;
using BuildingBlocks.Tenancy;
using BuildingBlocks.Web.ActorTypeAuthorization;
using BuildingBlocks.Web.Platform;
using BuildingBlocks.Web.RateLimiting;
using BuildingBlocks.Web.Results;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.ModelBinding;
using TaxVision.Correspondence.Application.Backfill;
using TaxVision.Correspondence.Application.Ingest;
using Wolverine;

namespace TaxVision.Correspondence.Api.Controllers;

/// <summary>
/// Reposiciones de plataforma de Correspondence. Las llama un PlatformAdmin (por el Gateway) o un token de servicio
/// emitido para la PlatformTenant (M2M, contenedor a contenedor). Nunca un usuario de oficina.
/// </summary>
[ApiController]
[AllowActorTypes(ActorType.PlatformAdmin, ActorType.Service)]
public sealed class CorrespondenceAdminController(IMessageBus bus) : ControllerBase
{
    /// <summary>Motivo de la reposición: en el cuerpo, nunca en la URL.</summary>
    public sealed record RepairRequest(string? Reason);

    /// <summary>
    /// Reposición COR-02: saca de cada hilo los correos de otro cliente (consulta Q-COR-3). <c>dryRun=true</c> (por
    /// defecto) solo cuenta. Con <c>dryRun=false</c> repara un hilo por transacción y reporta los que fallaron.
    /// Idempotente.
    /// </summary>
    [HttpPost("correspondence/admin/repair-cross-customer-threads")]
    [HasPermissionForActor(ActorType.PlatformAdmin, PlatformPermissions.OperationsRepair)]
    [RateLimitExempt("Reposición de plataforma (PlatformAdmin o M2M de la PlatformTenant), una corrida por oficina.")]
    [ProducesResponseType<RepairCrossCustomerThreadsReport>(StatusCodes.Status200OK)]
    [ProducesResponseType<Error>(StatusCodes.Status400BadRequest)]
    [ProducesResponseType(StatusCodes.Status403Forbidden)]
    public async Task<IActionResult> RepairCrossCustomerThreads(
        [FromQuery] Guid tenantId,
        [FromBody(EmptyBodyBehavior = EmptyBodyBehavior.Allow)] RepairRequest? request,
        [FromQuery] bool dryRun = true,
        CancellationToken ct = default
    )
    {
        if (!IsPlatformCaller())
            return Forbid();

        var result = await bus.InvokeAsync<Result<RepairCrossCustomerThreadsReport>>(
            new RepairCrossCustomerThreadsCommand(
                tenantId,
                dryRun,
                request?.Reason ?? "",
                HttpContext.GetPlatformOperatorStamp()
            ),
            ct
        );
        return result.IsSuccess ? Ok(result.Value) : StatusCode(result.Error.ToHttpStatusCode(), result.Error);
    }

    /// <summary>
    /// Backfill de File Library: re-declara a CloudStorage los adjuntos de cada enviado de la oficina.
    /// <c>dryRun=true</c> (por defecto) solo cuenta. Idempotente.
    /// </summary>
    [HttpPost("correspondence/admin/redeclare-file-sources")]
    [HasPermissionForActor(ActorType.PlatformAdmin, PlatformPermissions.OperationsRepair)]
    [RateLimitExempt("Reposición de plataforma (PlatformAdmin o M2M de la PlatformTenant), una corrida por oficina.")]
    [ProducesResponseType<RedeclareFileSourcesReport>(StatusCodes.Status200OK)]
    [ProducesResponseType<Error>(StatusCodes.Status400BadRequest)]
    [ProducesResponseType(StatusCodes.Status403Forbidden)]
    public async Task<IActionResult> RedeclareFileSources(
        [FromQuery] Guid tenantId,
        [FromBody(EmptyBodyBehavior = EmptyBodyBehavior.Allow)] RepairRequest? request,
        [FromQuery] bool dryRun = true,
        CancellationToken ct = default
    )
    {
        if (!IsPlatformCaller())
            return Forbid();

        var result = await bus.InvokeAsync<Result<RedeclareFileSourcesReport>>(
            new RedeclareFileSourcesCommand(
                tenantId,
                dryRun,
                request?.Reason ?? "",
                HttpContext.GetPlatformOperatorStamp()
            ),
            ct
        );
        return result.IsSuccess ? Ok(result.Value) : StatusCode(result.Error.ToHttpStatusCode(), result.Error);
    }

    // Un token de servicio solo vale si es de la PlatformTenant: el de una oficina no puede tocar otra.
    private bool IsPlatformCaller() =>
        User.IsPlatformAdmin()
        || (
            User.GetActorType() == ActorType.Service
            && User.TryGetTenantId(out var callerTenantId)
            && callerTenantId == PlatformTenant.Id
        );
}
