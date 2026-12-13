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
using TaxVision.CloudStorage.Application.Abstractions;
using TaxVision.CloudStorage.Application.Moderation;
using Wolverine;

namespace TaxVision.CloudStorage.Api.Controllers;

/// <summary>
/// PC-20 (D-106): bloquear y conservar como prueba cualquier archivo, buscándolo por oficina e id o por el enlace de
/// una denuncia. Permiso propio, aparte del de la cola de moderación; siempre con ticket.
/// </summary>
[ApiController]
[Route("storage/admin/content-moderation/files")]
[Authorize]
[AllowActorTypes(ActorType.PlatformAdmin)]
[HasPermission(CloudStoragePermissions.ModerationBlock)]
public sealed class EvidenceBlockAdminController(IMessageBus bus, ICorrelationContext correlation) : ControllerBase
{
    public sealed record FindFileRequest(Guid? TenantId, Guid? FileId, string? Link);

    public sealed record ReasonRequest(string? Reason);

    /// <summary>POST porque el enlace puede llevar un token; no debe quedar en la URL.</summary>
    [HttpPost("find")]
    [RateLimit("cloudstorage.f.admin_read")]
    [ProducesResponseType<ModerationFileView>(StatusCodes.Status200OK)]
    public async Task<IActionResult> Find(FindFileRequest request, CancellationToken ct) =>
        ToActionResult(
            await bus.InvokeAsync<Result<ModerationFileView>>(
                new FindModerationFileQuery(
                    request.TenantId,
                    request.FileId,
                    request.Link,
                    HttpContext.GetPlatformOperatorStamp(),
                    HttpContext.GetPlatformTicket()
                ),
                ct
            )
        );

    [HttpPost("{tenantId:guid}/{fileId:guid}/block")]
    [RequireRecentAuthentication(Minutes = 10)]
    [RateLimit("cloudstorage.g.legal_manage")]
    [ProducesResponseType<ModerationFileView>(StatusCodes.Status200OK)]
    public async Task<IActionResult> Block(Guid tenantId, Guid fileId, ReasonRequest request, CancellationToken ct)
    {
        if (!User.TryGetUserId(out var actorId))
            return Unauthorized();
        return ToActionResult(
            await bus.InvokeAsync<Result<ModerationFileView>>(
                new BlockFileAsEvidenceCommand(
                    tenantId,
                    fileId,
                    actorId,
                    request.Reason,
                    AuditContext(),
                    HttpContext.GetPlatformOperatorStamp(),
                    HttpContext.GetPlatformTicket()
                ),
                ct
            )
        );
    }

    [HttpPost("{tenantId:guid}/{fileId:guid}/unblock")]
    [RequireRecentAuthentication(Minutes = 10)]
    [RateLimit("cloudstorage.g.legal_manage")]
    [ProducesResponseType<ModerationFileView>(StatusCodes.Status200OK)]
    public async Task<IActionResult> Unblock(Guid tenantId, Guid fileId, ReasonRequest request, CancellationToken ct)
    {
        if (!User.TryGetUserId(out var actorId))
            return Unauthorized();
        return ToActionResult(
            await bus.InvokeAsync<Result<ModerationFileView>>(
                new UndoEvidenceBlockCommand(
                    tenantId,
                    fileId,
                    actorId,
                    request.Reason,
                    AuditContext(),
                    HttpContext.GetPlatformOperatorStamp(),
                    HttpContext.GetPlatformTicket()
                ),
                ct
            )
        );
    }

    private IActionResult ToActionResult<T>(Result<T> result) =>
        result.IsSuccess ? Ok(result.Value) : StatusCode(result.Error.ToHttpStatusCode(), result.Error);

    private RequestAuditContext AuditContext() =>
        new(
            HttpContext.Connection.RemoteIpAddress?.ToString(),
            Request.Headers.UserAgent.ToString(),
            correlation.CorrelationId
        );
}
