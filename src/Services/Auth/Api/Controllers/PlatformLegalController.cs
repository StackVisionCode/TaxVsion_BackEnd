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
using TaxVision.Auth.Api.Common;
using TaxVision.Auth.Application.Terms.Legal;
using TaxVision.Auth.Application.Terms.Versions.Commands;
using TaxVision.Auth.Domain.Terms;
using Wolverine;

namespace TaxVision.Auth.Api.Controllers;

/// <summary>
/// Legal Center de la consola (F9): historial con aceptación, borradores en Markdown, vista previa y publicar desde
/// un borrador (motivo + re-autenticación). Leer pide <c>platform.legal.read</c>; escribir, <c>platform.terms.publish</c>.
/// </summary>
[ApiController]
[Route("auth/platform/legal")]
[Authorize]
[AllowActorTypes(ActorType.PlatformAdmin)]
public sealed class PlatformLegalController(IMessageBus bus) : ControllerBase
{
    public sealed record CreateDraftRequest(TermsKind Kind, string Version, string Locale, Guid? CopyFromVersionId);

    public sealed record EditDraftRequest(string Version, string Markdown, int ExpectedRevision);

    public sealed record PublishDraftRequest(int ExpectedRevision, string Reason, bool RequiresReacceptance);

    public sealed record PreviewRequest(string Markdown);

    public sealed record PreviewResponse(string Html);

    [HttpGet("versions")]
    [HasPermission(PlatformPermissions.LegalRead)]
    [RateLimit("auth.f.user_read")]
    [ProducesResponseType<LegalVersionsResponse>(StatusCodes.Status200OK)]
    public async Task<IActionResult> GetVersions(
        [FromQuery] TermsKind? kind,
        [FromQuery] string? locale,
        CancellationToken ct
    ) => Ok(await bus.InvokeAsync<LegalVersionsResponse>(new ListLegalVersionsQuery(kind, locale), ct));

    [HttpGet("versions/{versionId:guid}/source")]
    [HasPermission(PlatformPermissions.LegalRead)]
    [RateLimit("auth.f.user_read")]
    [ProducesResponseType<LegalVersionSource>(StatusCodes.Status200OK)]
    [ProducesResponseType<Error>(StatusCodes.Status404NotFound)]
    public async Task<IActionResult> GetVersionSource(Guid versionId, CancellationToken ct)
    {
        var result = await bus.InvokeAsync<Result<LegalVersionSource>>(new GetLegalVersionSourceQuery(versionId), ct);
        return result.IsSuccess ? Ok(result.Value) : StatusCode(StatusFor(result.Error), result.Error);
    }

    [HttpGet("drafts")]
    [HasPermission(PlatformPermissions.LegalRead)]
    [RateLimit("auth.f.user_read")]
    [ProducesResponseType<IReadOnlyList<TermsDraftSummary>>(StatusCodes.Status200OK)]
    public async Task<IActionResult> GetDrafts(CancellationToken ct) =>
        Ok(await bus.InvokeAsync<IReadOnlyList<TermsDraftSummary>>(new ListTermsDraftsQuery(), ct));

    [HttpGet("drafts/{draftId:guid}")]
    [HasPermission(PlatformPermissions.LegalRead)]
    [RateLimit("auth.f.user_read")]
    [ProducesResponseType<TermsDraftResponse>(StatusCodes.Status200OK)]
    [ProducesResponseType<Error>(StatusCodes.Status404NotFound)]
    public async Task<IActionResult> GetDraft(Guid draftId, CancellationToken ct)
    {
        var result = await bus.InvokeAsync<Result<TermsDraftResponse>>(new GetTermsDraftQuery(draftId), ct);
        return result.IsSuccess ? Ok(result.Value) : StatusCode(StatusFor(result.Error), result.Error);
    }

    /// <summary>El mismo HTML que se publicaría, sin guardar nada.</summary>
    [HttpPost("preview")]
    [HasPermission(PlatformPermissions.LegalRead)]
    [RateLimit("auth.f.user_read")]
    [ProducesResponseType<PreviewResponse>(StatusCodes.Status200OK)]
    [ProducesResponseType<Error>(StatusCodes.Status400BadRequest)]
    public IActionResult Preview(PreviewRequest request)
    {
        if (request.Markdown is null || request.Markdown.Length > TermsDraft.MaxMarkdownLength)
            return BadRequest(LegalErrors.DocumentTooLong);
        return Ok(new PreviewResponse(LegalMarkdown.ToHtml(request.Markdown)));
    }

    [HttpPost("drafts")]
    [HasPermission(PlatformPermissions.TermsPublish)]
    [RateLimit("auth.g.user_manage")]
    [ProducesResponseType<TermsDraftResponse>(StatusCodes.Status201Created)]
    [ProducesResponseType<Error>(StatusCodes.Status400BadRequest)]
    [ProducesResponseType<Error>(StatusCodes.Status404NotFound)]
    public async Task<IActionResult> CreateDraft(CreateDraftRequest request, CancellationToken ct)
    {
        if (!User.TryGetUserId(out var userId))
            return Unauthorized();

        var result = await bus.InvokeAsync<Result<TermsDraftResponse>>(
            new CreateTermsDraftCommand(
                request.Kind,
                request.Version,
                request.Locale,
                request.CopyFromVersionId,
                userId,
                HttpContext.GetPlatformOperatorStamp()
            ),
            ct
        );
        return result.IsSuccess
            ? Created($"/auth/platform/legal/drafts/{result.Value.Id}", result.Value)
            : StatusCode(StatusFor(result.Error), result.Error);
    }

    [HttpPut("drafts/{draftId:guid}")]
    [HasPermission(PlatformPermissions.TermsPublish)]
    [RateLimit("auth.g.user_manage")]
    [ProducesResponseType<TermsDraftResponse>(StatusCodes.Status200OK)]
    [ProducesResponseType<Error>(StatusCodes.Status400BadRequest)]
    [ProducesResponseType<Error>(StatusCodes.Status404NotFound)]
    [ProducesResponseType<Error>(StatusCodes.Status409Conflict)]
    public async Task<IActionResult> EditDraft(Guid draftId, EditDraftRequest request, CancellationToken ct)
    {
        if (!User.TryGetUserId(out var userId))
            return Unauthorized();

        var result = await bus.InvokeAsync<Result<TermsDraftResponse>>(
            new EditTermsDraftCommand(
                draftId,
                request.Version,
                request.Markdown,
                request.ExpectedRevision,
                userId,
                HttpContext.GetPlatformOperatorStamp()
            ),
            ct
        );
        return result.IsSuccess ? Ok(result.Value) : StatusCode(StatusFor(result.Error), result.Error);
    }

    [HttpDelete("drafts/{draftId:guid}")]
    [HasPermission(PlatformPermissions.TermsPublish)]
    [RateLimit("auth.g.user_manage")]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    [ProducesResponseType<Error>(StatusCodes.Status404NotFound)]
    public async Task<IActionResult> DiscardDraft(Guid draftId, CancellationToken ct)
    {
        var result = await bus.InvokeAsync<Result>(
            new DiscardTermsDraftCommand(draftId, HttpContext.GetPlatformOperatorStamp()),
            ct
        );
        return result.IsSuccess ? NoContent() : StatusCode(StatusFor(result.Error), result.Error);
    }

    [HttpPost("drafts/{draftId:guid}/publish")]
    [HasPermission(PlatformPermissions.TermsPublish)]
    [RequireRecentAuthentication]
    [RateLimit("auth.g.terms_version_publish")]
    [ProducesResponseType<TermsVersionResponse>(StatusCodes.Status201Created)]
    [ProducesResponseType<Error>(StatusCodes.Status400BadRequest)]
    [ProducesResponseType<Error>(StatusCodes.Status404NotFound)]
    [ProducesResponseType<Error>(StatusCodes.Status409Conflict)]
    public async Task<IActionResult> PublishDraft(Guid draftId, PublishDraftRequest request, CancellationToken ct)
    {
        if (!User.TryGetUserId(out var userId))
            return Unauthorized();

        var result = await bus.InvokeAsync<Result<TermsVersionResponse>>(
            new PublishTermsDraftCommand(
                draftId,
                request.ExpectedRevision,
                request.Reason,
                request.RequiresReacceptance,
                userId,
                HttpContext.GetPlatformOperatorStamp()
            ),
            ct
        );
        return result.IsSuccess
            ? StatusCode(StatusCodes.Status201Created, result.Value)
            : StatusCode(StatusFor(result.Error), result.Error);
    }

    // Códigos propios del Legal Center; el mapeo común de BuildingBlocks no se toca.
    private static int StatusFor(Error error) =>
        error.Code switch
        {
            "Legal.DraftNotFound" or "Legal.VersionNotFound" => StatusCodes.Status404NotFound,
            "Legal.DraftConflict" or "Legal.VersionTaken" => StatusCodes.Status409Conflict,
            _ => error.ToHttpStatusCode(),
        };
}
