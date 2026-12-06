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
using TaxVision.CloudStorage.Api.Common;
using TaxVision.CloudStorage.Application.Abstractions;
using TaxVision.CloudStorage.Application.Legal;
using Wolverine;

namespace TaxVision.CloudStorage.Api.Controllers;

/// <summary>
/// Fase L1.3 — contranotificación DMCA (17 U.S.C. § 512) de la propia oficina. Nunca CustomerPortal. Registrar y
/// reinstalar son de la plataforma y viven en <see cref="DmcaAdminController"/> con la oficina objetivo en la ruta.
/// </summary>
[ApiController]
[Route("storage/legal/dmca-notices")]
[Authorize]
[AllowActorTypes(ActorType.TenantEmployee, ActorType.TenantAdmin, ActorType.PlatformAdmin)]
public sealed class LegalController(IMessageBus bus, ICorrelationContext correlation) : ControllerBase
{
    public sealed record CounterNoticeRequest(string CounterNoticeText);

    /// <summary>El tenant/uploader disputa un takedown recibido sobre un archivo propio.</summary>
    [HttpPost("{dmcaNoticeId:guid}/counter-notice")]
    [HasPermission(CloudStoragePermissions.DmcaCounterNotice)]
    [RateLimit("cloudstorage.g.legal_manage")]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    public async Task<IActionResult> SubmitCounterNotice(
        Guid dmcaNoticeId,
        CounterNoticeRequest request,
        CancellationToken ct
    )
    {
        if (!User.TryGet(out var tenantId, out var actorId, out var scope))
            return Unauthorized();

        var result = await bus.InvokeAsync<Result>(
            new SubmitDmcaCounterNoticeCommand(
                tenantId,
                actorId,
                dmcaNoticeId,
                request.CounterNoticeText,
                scope,
                AuditContext(),
                HttpContext.GetPlatformOperatorStamp()
            ),
            ct
        );
        return result.IsSuccess ? NoContent() : StatusCode(result.Error.ToHttpStatusCode(), result.Error);
    }

    private RequestAuditContext AuditContext() =>
        new(
            HttpContext.Connection.RemoteIpAddress?.ToString(),
            Request.Headers.UserAgent.ToString(),
            correlation.CorrelationId
        );
}
