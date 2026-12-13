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
using TaxVision.CloudStorage.Application.Files.Commands;
using TaxVision.CloudStorage.Application.Moderation;
using TaxVision.CloudStorage.Application.Quotas;
using TaxVision.CloudStorage.Domain.Files;
using TaxVision.CloudStorage.Domain.Moderation;
using Wolverine;

namespace TaxVision.CloudStorage.Api.Controllers;

/// <summary>
/// Moderación de contenido (T-20): política de umbrales y cola de revisión de archivos marcados.
/// Solo PlatformAdmin y cross-tenant: la oficina nunca ve ni decide sobre lo marcado. Sin pantalla
/// todavía; se opera por API.
/// </summary>
[ApiController]
[Route("storage/admin/content-moderation")]
[Authorize]
[AllowActorTypes(ActorType.PlatformAdmin)]
[HasPermission(CloudStoragePermissions.ModerationManage)]
public sealed class ContentModerationAdminController(IMessageBus bus, ICorrelationContext correlation) : ControllerBase
{
    public sealed record UpdatePolicyRequest(
        bool Enabled,
        double BlockThreshold,
        double ReviewThreshold,
        bool ScanVideos,
        int FrameIntervalSeconds,
        int MaxFrames,
        long MaxScanBytes,
        IReadOnlyList<string>? ExcludedFolders,
        bool FailClosed
    );

    public sealed record ReviewNotesRequest(string? Notes);

    public sealed record CyberTiplineReportRequest(string? ReportNumber);

    [HttpGet("policy")]
    [RateLimit("cloudstorage.f.admin_read")]
    [ProducesResponseType<ContentModerationPolicyView>(StatusCodes.Status200OK)]
    public async Task<IActionResult> GetPolicy(CancellationToken ct) =>
        ToActionResult(
            await bus.InvokeAsync<Result<ContentModerationPolicyView>>(new GetContentModerationPolicyQuery(), ct)
        );

    [HttpPut("policy")]
    [RateLimit("cloudstorage.g.settings_manage")]
    [ProducesResponseType<ContentModerationPolicyView>(StatusCodes.Status200OK)]
    public async Task<IActionResult> UpdatePolicy(UpdatePolicyRequest request, CancellationToken ct)
    {
        if (!User.TryGetUserId(out var actorId))
            return Unauthorized();
        if (!ModerationFolderNames.TryParse(request.ExcludedFolders, out var excluded))
            return BadRequest(ContentModerationErrors.InvalidFolderType);

        var settings = new ContentModerationSettings(
            request.Enabled,
            request.BlockThreshold,
            request.ReviewThreshold,
            request.ScanVideos,
            request.FrameIntervalSeconds,
            request.MaxFrames,
            request.MaxScanBytes,
            excluded,
            request.FailClosed
        );
        return ToActionResult(
            await bus.InvokeAsync<Result<ContentModerationPolicyView>>(
                new UpdateContentModerationPolicyCommand(settings, actorId, HttpContext.GetPlatformOperatorStamp()),
                ct
            )
        );
    }

    [HttpGet("policy/audit")]
    [RateLimit("cloudstorage.f.admin_read")]
    [ProducesResponseType<IReadOnlyList<ContentModerationPolicyAuditView>>(StatusCodes.Status200OK)]
    public async Task<IActionResult> PolicyAudit(
        [FromQuery] int skip = 0,
        [FromQuery] int take = 50,
        CancellationToken ct = default
    ) =>
        Ok(
            await bus.InvokeAsync<IReadOnlyList<ContentModerationPolicyAuditView>>(
                new ListContentModerationPolicyAuditQuery(skip, take),
                ct
            )
        );

    /// <summary>status = PendingReview (por decidir, por defecto) o BlockedByPolicy.</summary>
    [HttpGet("review")]
    [RateLimit("cloudstorage.f.admin_read")]
    [ProducesResponseType<IReadOnlyList<ContentReviewItemView>>(StatusCodes.Status200OK)]
    public async Task<IActionResult> ReviewQueue(
        [FromQuery] string status = nameof(FileStatus.PendingReview),
        [FromQuery] int skip = 0,
        [FromQuery] int take = 50,
        CancellationToken ct = default
    )
    {
        if (!Enum.TryParse<FileStatus>(status, ignoreCase: true, out var parsed) || long.TryParse(status, out _))
            return BadRequest(ContentModerationErrors.NotUnderModeration);
        return ToActionResult(
            await bus.InvokeAsync<Result<IReadOnlyList<ContentReviewItemView>>>(
                new ListContentReviewQueueQuery(parsed, skip, take),
                ct
            )
        );
    }

    [HttpGet("review/{tenantId:guid}/{fileId:guid}/preview")]
    [RateLimit("cloudstorage.f.admin_read")]
    [ProducesResponseType<ContentReviewPreviewView>(StatusCodes.Status200OK)]
    public async Task<IActionResult> Preview(Guid tenantId, Guid fileId, CancellationToken ct)
    {
        if (!User.TryGetUserId(out var actorId))
            return Unauthorized();
        return ToActionResult(
            await bus.InvokeAsync<Result<ContentReviewPreviewView>>(
                new PreviewContentReviewFileCommand(
                    tenantId,
                    fileId,
                    actorId,
                    AuditContext(),
                    HttpContext.GetPlatformOperatorStamp(),
                    HttpContext.GetPlatformTicket()
                ),
                ct
            )
        );
    }

    // F3-02 (PC-19): las decisiones de revisión piden reautenticación reciente, igual que DMCA.
    [HttpPost("review/{tenantId:guid}/{fileId:guid}/approve")]
    [RequireRecentAuthentication(Minutes = 10)]
    [RateLimit("cloudstorage.g.legal_manage")]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    public async Task<IActionResult> Approve(Guid tenantId, Guid fileId, CancellationToken ct)
    {
        if (!User.TryGetUserId(out var actorId))
            return Unauthorized();
        var result = await bus.InvokeAsync<Result>(
            new ApproveContentReviewCommand(
                tenantId,
                fileId,
                actorId,
                AuditContext(),
                HttpContext.GetPlatformOperatorStamp()
            ),
            ct
        );
        return result.IsSuccess ? NoContent() : StatusCode(result.Error.ToHttpStatusCode(), result.Error);
    }

    [HttpPost("review/{tenantId:guid}/{fileId:guid}/reject")]
    [RequireRecentAuthentication(Minutes = 10)]
    [RateLimit("cloudstorage.g.legal_manage")]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    public async Task<IActionResult> Reject(
        Guid tenantId,
        Guid fileId,
        ReviewNotesRequest request,
        CancellationToken ct
    )
    {
        if (!User.TryGetUserId(out var actorId))
            return Unauthorized();
        var result = await bus.InvokeAsync<Result>(
            new RejectContentReviewCommand(
                tenantId,
                fileId,
                actorId,
                request.Notes,
                AuditContext(),
                HttpContext.GetPlatformOperatorStamp()
            ),
            ct
        );
        return result.IsSuccess ? NoContent() : StatusCode(result.Error.ToHttpStatusCode(), result.Error);
    }

    /// <summary>
    /// F1-10 (PC-09, D-43): empieza el reporte manual a NCMEC. Abre el caso con el ticket, retiene el archivo con
    /// legal hold y devuelve el enlace del CyberTipline; no envía nada a NCMEC.
    /// </summary>
    [HttpPost("review/{tenantId:guid}/{fileId:guid}/report")]
    [RequireRecentAuthentication(Minutes = 10)]
    [RateLimit("cloudstorage.g.legal_manage")]
    [ProducesResponseType<ReportContentReviewFileResponse>(StatusCodes.Status200OK)]
    public async Task<IActionResult> Report(
        Guid tenantId,
        Guid fileId,
        ReviewNotesRequest request,
        CancellationToken ct
    )
    {
        if (!User.TryGetUserId(out var actorId))
            return Unauthorized();
        return ToActionResult(
            await bus.InvokeAsync<Result<ReportContentReviewFileResponse>>(
                new ReportContentReviewFileCommand(
                    tenantId,
                    fileId,
                    actorId,
                    request.Notes,
                    AuditContext(),
                    HttpContext.GetPlatformOperatorStamp(),
                    HttpContext.GetPlatformTicket()
                ),
                ct
            )
        );
    }

    /// <summary>F1-10 (PC-09): número del reporte que dio el CyberTipline; cierra el caso.</summary>
    [HttpPost("review/{tenantId:guid}/{fileId:guid}/report/cybertipline")]
    [RequireRecentAuthentication(Minutes = 10)]
    [RateLimit("cloudstorage.g.legal_manage")]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    public async Task<IActionResult> RecordCyberTiplineReport(
        Guid tenantId,
        Guid fileId,
        CyberTiplineReportRequest request,
        CancellationToken ct
    )
    {
        if (!User.TryGetUserId(out var actorId))
            return Unauthorized();
        var result = await bus.InvokeAsync<Result>(
            new RecordCyberTiplineReportCommand(
                tenantId,
                fileId,
                actorId,
                request.ReportNumber,
                AuditContext(),
                HttpContext.GetPlatformOperatorStamp()
            ),
            ct
        );
        return result.IsSuccess ? NoContent() : StatusCode(result.Error.ToHttpStatusCode(), result.Error);
    }

    /// <summary>CST-2: vuelve a escanear un archivo ScanFailed cuyo objeto sigue guardado (reserva cuota de nuevo).</summary>
    [HttpPost("scan/{tenantId:guid}/{fileId:guid}/rescan")]
    [RateLimit("cloudstorage.g.legal_manage")]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    public async Task<IActionResult> Rescan(Guid tenantId, Guid fileId, CancellationToken ct)
    {
        if (!User.TryGetUserId(out var actorId))
            return Unauthorized();
        var result = await bus.InvokeAsync<Result>(
            new RescanFileCommand(tenantId, fileId, actorId, HttpContext.GetPlatformOperatorStamp()),
            ct
        );
        return result.IsSuccess ? NoContent() : StatusCode(result.Error.ToHttpStatusCode(), result.Error);
    }

    /// <summary>CST-5: reposición por tenant; fija Used/Reserved desde Files (idempotente). Solo tras revisar Q-CST-5.</summary>
    [HttpPost("quota/{tenantId:guid}/recalculate")]
    [RateLimit("cloudstorage.g.legal_manage")]
    [ProducesResponseType<RecalculateTenantQuotaResponse>(StatusCodes.Status200OK)]
    public async Task<IActionResult> RecalculateQuota(Guid tenantId, CancellationToken ct)
    {
        if (!User.TryGetUserId(out var actorId))
            return Unauthorized();
        return ToActionResult(
            await bus.InvokeAsync<Result<RecalculateTenantQuotaResponse>>(
                new RecalculateTenantQuotaCommand(tenantId, actorId, HttpContext.GetPlatformOperatorStamp()),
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
