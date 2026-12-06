using BuildingBlocks.ActorTypeAuthorization;
using BuildingBlocks.Authorization;
using BuildingBlocks.Common;
using BuildingBlocks.Results;
using BuildingBlocks.Web.ActorTypeAuthorization;
using BuildingBlocks.Web.Platform;
using BuildingBlocks.Web.RateLimiting;
using BuildingBlocks.Web.Results;
using BuildingBlocks.Web.Security;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using TaxVision.CloudStorage.Api.Idempotency;
using TaxVision.CloudStorage.Application.Abstractions;
using TaxVision.CloudStorage.Application.Legal;
using TaxVision.CloudStorage.Domain.Legal;
using Wolverine;

namespace TaxVision.CloudStorage.Api.Controllers;

/// <summary>
/// V2-F8-L10: el equipo legal de la plataforma lista, registra y reinstala avisos DMCA (17 U.S.C. § 512) contra la
/// oficina dueña del archivo, que viaja en la ruta. Las escrituras piden permiso de plataforma, reautenticación de
/// 10 minutos y motivo, y respetan <c>Idempotency-Key</c>.
/// </summary>
[ApiController]
[Route("storage/admin/tenants/{tenantId:guid}/dmca-notices")]
[Authorize]
[AllowActorTypes(ActorType.PlatformAdmin)]
public sealed class DmcaAdminController(IMessageBus bus, ICorrelationContext correlation) : ControllerBase
{
    public sealed record RegisterDmcaTakedownRequest(
        Guid FileId,
        string ClaimantName,
        string ClaimantEmail,
        string CopyrightedWorkDescription,
        string InfringingMaterialDescription,
        bool SwornStatementAccepted,
        string? Reason
    );

    public sealed record ReinstateRequest(string? Reason, string? ResolutionNotes);

    /// <summary>Avisos de la oficina, del más nuevo al más viejo. Solo metadatos.</summary>
    [HttpGet]
    [HasPermission(PlatformPermissions.LegalDmcaRead)]
    [RateLimit("cloudstorage.f.admin_read")]
    [ProducesResponseType<DmcaNoticePage>(StatusCodes.Status200OK)]
    [ProducesResponseType<Error>(StatusCodes.Status400BadRequest)]
    public async Task<IActionResult> List(
        Guid tenantId,
        [FromQuery] string? status,
        [FromQuery] int page = 1,
        [FromQuery] int pageSize = 25,
        CancellationToken ct = default
    )
    {
        var result = await bus.InvokeAsync<Result<DmcaNoticePage>>(
            new ListDmcaNoticesQuery(tenantId, status, page, pageSize),
            ct
        );
        return result.IsSuccess ? Ok(result.Value) : StatusCode(StatusOf(result.Error), result.Error);
    }

    /// <summary>Registra el takedown: bloquea el archivo, lo pone bajo legal hold y avisa a la oficina.</summary>
    [HttpPost]
    [HasPermission(PlatformPermissions.LegalDmcaManage)]
    [RequireRecentAuthentication(Minutes = 10)]
    [AdminIdempotent]
    [RateLimit("cloudstorage.g.legal_manage")]
    [ProducesResponseType<object>(StatusCodes.Status201Created)]
    [ProducesResponseType<Error>(StatusCodes.Status400BadRequest)]
    [ProducesResponseType<Error>(StatusCodes.Status404NotFound)]
    [ProducesResponseType<Error>(StatusCodes.Status409Conflict)]
    public async Task<IActionResult> RegisterTakedown(
        Guid tenantId,
        RegisterDmcaTakedownRequest request,
        CancellationToken ct
    )
    {
        if (!User.TryGetUserId(out var actorId))
            return Unauthorized();

        var result = await bus.InvokeAsync<Result<Guid>>(
            new RegisterDmcaTakedownCommand(
                tenantId,
                actorId,
                request.FileId,
                request.ClaimantName,
                request.ClaimantEmail,
                request.CopyrightedWorkDescription,
                request.InfringingMaterialDescription,
                request.SwornStatementAccepted,
                AuditContext(),
                request.Reason,
                HttpContext.GetPlatformOperatorStamp()
            ),
            ct
        );
        return result.IsSuccess
            ? StatusCode(StatusCodes.Status201Created, new { dmcaNoticeId = result.Value })
            : StatusCode(StatusOf(result.Error), result.Error);
    }

    /// <summary>Cierra el expediente reinstalando el archivo de la oficina.</summary>
    [HttpPost("{dmcaNoticeId:guid}/reinstate")]
    [HasPermission(PlatformPermissions.LegalDmcaManage)]
    [RequireRecentAuthentication(Minutes = 10)]
    [AdminIdempotent]
    [RateLimit("cloudstorage.g.legal_manage")]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    [ProducesResponseType<Error>(StatusCodes.Status400BadRequest)]
    [ProducesResponseType<Error>(StatusCodes.Status404NotFound)]
    [ProducesResponseType<Error>(StatusCodes.Status409Conflict)]
    public async Task<IActionResult> Reinstate(
        Guid tenantId,
        Guid dmcaNoticeId,
        ReinstateRequest request,
        CancellationToken ct
    )
    {
        if (!User.TryGetUserId(out var actorId))
            return Unauthorized();

        var result = await bus.InvokeAsync<Result>(
            new ReinstateDmcaFileCommand(
                tenantId,
                actorId,
                dmcaNoticeId,
                request.ResolutionNotes,
                AuditContext(),
                request.Reason,
                HttpContext.GetPlatformOperatorStamp()
            ),
            ct
        );
        return result.IsSuccess ? NoContent() : StatusCode(StatusOf(result.Error), result.Error);
    }

    // Un aviso abierto repetido o un cambio de estado imposible es conflicto; el aviso que no existe, 404.
    private static int StatusOf(Error error) =>
        error.Code == DmcaErrors.ActiveNoticeAlreadyExists.Code || error.Code == DmcaErrors.InvalidTransition.Code
            ? StatusCodes.Status409Conflict
        : error.Code == DmcaErrors.NotFound.Code ? StatusCodes.Status404NotFound
        : error.ToHttpStatusCode();

    private RequestAuditContext AuditContext() =>
        new(
            HttpContext.Connection.RemoteIpAddress?.ToString(),
            Request.Headers.UserAgent.ToString(),
            correlation.CorrelationId
        );
}
