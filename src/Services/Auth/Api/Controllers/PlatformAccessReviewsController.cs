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
using TaxVision.Auth.Application.Platform.AccessReviews;
using TaxVision.Auth.Domain.Platform;
using Wolverine;

namespace TaxVision.Auth.Api.Controllers;

/// <summary>
/// Revisión trimestral de accesos (V2-F4-L05, D NR-13). Todo pide access_review.manage; registrar, además,
/// reautenticación, y queda en la auditoría con el sello del operador. Retirar no desactiva a nadie.
/// </summary>
[ApiController]
[Route("auth/platform/access-reviews")]
[Authorize]
[AllowActorTypes(ActorType.PlatformAdmin)]
public sealed class PlatformAccessReviewsController(IMessageBus bus) : ControllerBase
{
    public sealed record AccessReviewDecisionBody(Guid UserId, AccessReviewDecision Decision, string? Note);

    public sealed record RecordAccessReviewRequest(IReadOnlyList<AccessReviewDecisionBody>? Decisions, string? Reason);

    [HttpPost]
    [HasPermission(PlatformPermissions.SecurityAccessReviewManage)]
    [RequireRecentAuthentication]
    [RateLimit("auth.g.user_manage")]
    [ProducesResponseType<PlatformAccessReviewRecordedResponse>(StatusCodes.Status200OK)]
    [ProducesResponseType<Error>(StatusCodes.Status400BadRequest)]
    [ProducesResponseType<Error>(StatusCodes.Status403Forbidden)]
    public async Task<IActionResult> Record(RecordAccessReviewRequest request, CancellationToken ct)
    {
        if (!User.TryGetUserId(out var userId))
            return Unauthorized();

        var decisions = (request.Decisions ?? [])
            .Select(decision => new AccessReviewDecisionInput(decision.UserId, decision.Decision, decision.Note))
            .ToList();
        var result = await bus.InvokeAsync<Result<PlatformAccessReviewRecordedResponse>>(
            new RecordPlatformAccessReviewCommand(
                userId,
                decisions,
                request.Reason,
                HttpContext.GetPlatformOperatorStamp()
            ),
            ct
        );
        return result.IsSuccess ? Ok(result.Value) : Failure(result.Error);
    }

    [HttpGet]
    [HasPermission(PlatformPermissions.SecurityAccessReviewManage)]
    [RateLimit("auth.f.user_read")]
    [ProducesResponseType<IReadOnlyList<PlatformAccessReviewSummary>>(StatusCodes.Status200OK)]
    public async Task<IActionResult> List(CancellationToken ct) =>
        Ok(await bus.InvokeAsync<IReadOnlyList<PlatformAccessReviewSummary>>(new ListPlatformAccessReviewsQuery(), ct));

    [HttpGet("{reviewId:guid}")]
    [HasPermission(PlatformPermissions.SecurityAccessReviewManage)]
    [RateLimit("auth.f.user_read")]
    [ProducesResponseType<PlatformAccessReviewDetail>(StatusCodes.Status200OK)]
    [ProducesResponseType<Error>(StatusCodes.Status404NotFound)]
    public async Task<IActionResult> Get(Guid reviewId, CancellationToken ct)
    {
        var result = await bus.InvokeAsync<Result<PlatformAccessReviewDetail>>(
            new GetPlatformAccessReviewQuery(reviewId),
            ct
        );
        return result.IsSuccess ? Ok(result.Value) : Failure(result.Error);
    }

    // Códigos propios de la revisión; el resto, por la regla común.
    private ObjectResult Failure(Error error) =>
        StatusCode(
            error.Code == PlatformAccessReviewErrors.NotFound.Code ? StatusCodes.Status404NotFound
                : error.Code == PlatformAccessReviewErrors.ReviewerNotAllowed.Code ? StatusCodes.Status403Forbidden
                : error.Code.StartsWith("AccessReview.", StringComparison.Ordinal) ? StatusCodes.Status400BadRequest
                : error.ToHttpStatusCode(),
            error
        );
}
