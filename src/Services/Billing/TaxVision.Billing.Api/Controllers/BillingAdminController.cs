using BuildingBlocks.ActorTypeAuthorization;
using BuildingBlocks.Authorization;
using BuildingBlocks.Results;
using BuildingBlocks.Web.ActorTypeAuthorization;
using BuildingBlocks.Web.Platform;
using BuildingBlocks.Web.RateLimiting;
using BuildingBlocks.Web.Results;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.ModelBinding;
using TaxVision.Billing.Application.Invoices.RedeclareFileSources;
using Wolverine;

namespace TaxVision.Billing.Api.Controllers;

/// <summary>Endpoints de la plataforma (PlatformAdmin) para mantenimiento de Billing.</summary>
[ApiController]
[Route("billing/admin")]
[AllowActorTypes(ActorType.PlatformAdmin)]
public sealed class BillingAdminController(IMessageBus bus) : ControllerBase
{
    /// <summary>Motivo de la reposición: en el cuerpo, nunca en la URL.</summary>
    public sealed record RedeclareFileSourcesRequest(string? Reason);

    /// <summary>
    /// Backfill (una vez por oficina): re-declara en CloudStorage el PDF vigente y el pagado de cada factura.
    /// <c>dryRun=true</c> (por defecto) solo cuenta. Idempotente.
    /// </summary>
    [HttpPost("redeclare-file-sources")]
    [HasPermission(PlatformPermissions.OperationsRepair)]
    [RateLimit("billing.g.invoice_manage")]
    [ProducesResponseType<RedeclaredFileSourcesReport>(StatusCodes.Status200OK)]
    [ProducesResponseType<Error>(StatusCodes.Status400BadRequest)]
    [ProducesResponseType(StatusCodes.Status401Unauthorized)]
    public async Task<IActionResult> RedeclareFileSources(
        [FromQuery] Guid tenantId,
        [FromBody(EmptyBodyBehavior = EmptyBodyBehavior.Allow)] RedeclareFileSourcesRequest? request,
        [FromQuery] bool dryRun = true,
        CancellationToken ct = default
    )
    {
        var result = await bus.InvokeAsync<Result<RedeclaredFileSourcesReport>>(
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
