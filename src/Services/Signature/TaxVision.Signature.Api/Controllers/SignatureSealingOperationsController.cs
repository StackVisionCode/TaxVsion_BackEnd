using BuildingBlocks.ActorTypeAuthorization;
using BuildingBlocks.Authorization;
using BuildingBlocks.Results;
using BuildingBlocks.Web.ActorTypeAuthorization;
using BuildingBlocks.Web.Platform;
using BuildingBlocks.Web.RateLimiting;
using BuildingBlocks.Web.Results;
using BuildingBlocks.Web.Security;
using BuildingBlocks.Web.Tenancy;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using TaxVision.Signature.Api.Idempotency;
using TaxVision.Signature.Application.Admin;
using TaxVision.Signature.Application.Platform;
using Wolverine;

namespace TaxVision.Signature.Api.Controllers;

/// <summary>Operación del sellado para la consola de plataforma: solo metadatos, cross-tenant, y reintento del fallido.</summary>
[ApiController]
[Route("signature/admin/sealing")]
[AllowActorTypes(ActorType.PlatformAdmin)]
public sealed class SignatureSealingOperationsController(IMessageBus bus) : ControllerBase
{
    /// <summary>Solicitudes con el sellado fallido. Sin <c>tenantId</c>, todas las oficinas.</summary>
    [HttpGet("failed")]
    [HasPermission(PlatformPermissions.ContentMetadataRead)]
    [RateLimit("signature.f.settings_read")]
    [ProducesResponseType(typeof(FailedSealsResponse), StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status401Unauthorized)]
    public async Task<IActionResult> ListFailed(
        [FromQuery] Guid? tenantId,
        [FromQuery] int take = 100,
        CancellationToken ct = default
    ) => Ok(await bus.InvokeAsync<FailedSealsResponse>(new ListFailedSealsQuery(tenantId, take), ct));

    /// <summary>Motivo del reintento: en el cuerpo, nunca en la URL.</summary>
    public sealed record RetrySealingRequest(string? Reason);

    /// <summary>
    /// Reintenta el sellado de una solicitud con el sellado fallido. Motivo 10–500, reautenticación reciente,
    /// auditoría del operador e <c>Idempotency-Key</c> respetada si viene. Responde solo metadatos.
    /// </summary>
    [HttpPost("tenants/{tenantId:guid}/requests/{requestId:guid}/retry")]
    [PlatformTenantRouteGuard]
    [HasPermission(PlatformPermissions.OperationsRepair)]
    [RequireRecentAuthentication(Minutes = 10)]
    [RateLimit("signature.g.admin_constraints_manage")]
    [AdminIdempotent]
    [ProducesResponseType<ResealReport>(StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(Error), StatusCodes.Status400BadRequest)]
    [ProducesResponseType(StatusCodes.Status401Unauthorized)]
    [ProducesResponseType(typeof(Error), StatusCodes.Status404NotFound)]
    [ProducesResponseType(typeof(Error), StatusCodes.Status409Conflict)]
    public async Task<IActionResult> RetryFailedSealing(
        Guid tenantId,
        Guid requestId,
        [FromBody] RetrySealingRequest request,
        CancellationToken ct
    )
    {
        var result = await bus.InvokeAsync<Result<ResealReport>>(
            new RetryFailedSealingCommand(tenantId, requestId, request.Reason, HttpContext.GetPlatformOperatorStamp()),
            ct
        );
        if (result.IsSuccess)
            return Ok(result.Value);
        var status =
            result.Error == RetryFailedSealingHandler.NotFound ? StatusCodes.Status404NotFound
            : result.Error == RetryFailedSealingHandler.NotFailed
            || result.Error.Code is "Signature.Request.NotCompleted" or "Signature.Request.NothingToSeal"
                ? StatusCodes.Status409Conflict
            : result.Error.ToHttpStatusCode();
        return StatusCode(status, result.Error);
    }

    /// <summary>Prueba en vivo de la TSA y caducidad del certificado de sellado.</summary>
    [HttpGet("status")]
    [HasPermission(PlatformPermissions.SystemHealthRead)]
    [RateLimit("signature.f.settings_read")]
    [ProducesResponseType(typeof(SealingStatusResponse), StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status401Unauthorized)]
    public async Task<IActionResult> GetStatus(CancellationToken ct) =>
        Ok(await bus.InvokeAsync<SealingStatusResponse>(new GetSealingStatusQuery(), ct));
}
