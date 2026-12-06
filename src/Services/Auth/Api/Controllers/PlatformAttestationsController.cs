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
using TaxVision.Auth.Api.Common;
using TaxVision.Auth.Application.Platform.Attestations;
using TaxVision.Auth.Domain.Platform;
using TaxVision.Auth.Domain.RefreshTokens;
using Wolverine;

namespace TaxVision.Auth.Api.Controllers;

/// <summary>
/// Aviso §7216 firmado por cada operador (DV2-22). Leer el vigente y firmarlo no pide permiso: cada operador actúa
/// sobre sí mismo, también con el token «solo aviso». Lo demás pide attestations.read o attestations.manage.
/// </summary>
[ApiController]
[Route("auth/platform/attestations")]
[Authorize]
[AllowActorTypes(ActorType.PlatformAdmin)]
public sealed class PlatformAttestationsController(IMessageBus bus) : ControllerBase
{
    public sealed record SignAttestationRequest(Guid VersionId, string? TypedFullName, bool? LocatedInUnitedStates);

    public sealed record DraftNoticeRequest(string? Text);

    public sealed record AttestationReasonRequest(string? Reason);

    public sealed record CorrectLocationRequest(bool? LocatedInUnitedStates, string? Reason);

    [HttpGet("current")]
    [RateLimit("auth.f.me_read")]
    [ProducesResponseType<CurrentOperatorNoticeResponse>(StatusCodes.Status200OK)]
    [ProducesResponseType<Error>(StatusCodes.Status404NotFound)]
    public async Task<IActionResult> GetCurrent(CancellationToken ct)
    {
        if (!User.TryGetUserId(out var userId))
            return Unauthorized();

        var result = await bus.InvokeAsync<Result<CurrentOperatorNoticeResponse>>(
            new GetCurrentOperatorNoticeQuery(userId),
            ct
        );
        return result.IsSuccess ? Ok(result.Value) : Failure(result.Error);
    }

    /// <summary>Firma la versión vigente y devuelve un access token nuevo de la misma sesión (el refresh no cambia).</summary>
    [HttpPost("current/sign")]
    [RateLimit("auth.g.user_manage")]
    [ProducesResponseType<SignOperatorAttestationResponse>(StatusCodes.Status200OK)]
    [ProducesResponseType<Error>(StatusCodes.Status400BadRequest)]
    [ProducesResponseType<Error>(StatusCodes.Status409Conflict)]
    public async Task<IActionResult> SignCurrent(SignAttestationRequest request, CancellationToken ct)
    {
        if (!User.TryGetUserId(out var userId) || !User.TryGetSessionId(out var sessionId))
            return Unauthorized();

        var result = await bus.InvokeAsync<Result<SignOperatorAttestationResponse>>(
            new SignOperatorAttestationCommand(
                userId,
                sessionId,
                CurrentSurface(),
                request.VersionId,
                request.TypedFullName,
                request.LocatedInUnitedStates,
                HttpContext.GetPlatformOperatorStamp()
            ),
            ct
        );
        return result.IsSuccess ? Ok(result.Value) : Failure(result.Error);
    }

    [HttpGet]
    [HasPermission(PlatformPermissions.SecurityAttestationsRead)]
    [RateLimit("auth.f.user_read")]
    [ProducesResponseType<OperatorAttestationsResponse>(StatusCodes.Status200OK)]
    public async Task<IActionResult> List(CancellationToken ct) =>
        Ok(await bus.InvokeAsync<OperatorAttestationsResponse>(new ListOperatorAttestationsQuery(), ct));

    [HttpGet("notices")]
    [HasPermission(PlatformPermissions.SecurityAttestationsRead)]
    [RateLimit("auth.f.user_read")]
    [ProducesResponseType<IReadOnlyList<OperatorNoticeItem>>(StatusCodes.Status200OK)]
    public async Task<IActionResult> ListNotices(CancellationToken ct) =>
        Ok(await bus.InvokeAsync<IReadOnlyList<OperatorNoticeItem>>(new ListOperatorNoticesQuery(), ct));

    [HttpPost("notices")]
    [HasPermission(PlatformPermissions.SecurityAttestationsManage)]
    [RateLimit("auth.g.user_manage")]
    [ProducesResponseType<OperatorNoticeDraftedResponse>(StatusCodes.Status200OK)]
    [ProducesResponseType<Error>(StatusCodes.Status400BadRequest)]
    public async Task<IActionResult> DraftNotice(DraftNoticeRequest request, CancellationToken ct)
    {
        if (!User.TryGetUserId(out var userId))
            return Unauthorized();

        var result = await bus.InvokeAsync<Result<OperatorNoticeDraftedResponse>>(
            new DraftOperatorNoticeCommand(userId, request.Text, HttpContext.GetPlatformOperatorStamp()),
            ct
        );
        return result.IsSuccess ? Ok(result.Value) : Failure(result.Error);
    }

    /// <summary>Publica una versión redactada por otra persona, con motivo. Publicada ya no cambia.</summary>
    [HttpPost("notices/{noticeId:guid}/publish")]
    [HasPermission(PlatformPermissions.SecurityAttestationsManage)]
    [RequireRecentAuthentication]
    [RateLimit("auth.g.user_manage")]
    [ProducesResponseType<OperatorNoticePublishedResponse>(StatusCodes.Status200OK)]
    [ProducesResponseType<Error>(StatusCodes.Status400BadRequest)]
    [ProducesResponseType<Error>(StatusCodes.Status403Forbidden)]
    [ProducesResponseType<Error>(StatusCodes.Status404NotFound)]
    [ProducesResponseType<Error>(StatusCodes.Status409Conflict)]
    public async Task<IActionResult> PublishNotice(
        Guid noticeId,
        AttestationReasonRequest request,
        CancellationToken ct
    )
    {
        if (!User.TryGetUserId(out var userId))
            return Unauthorized();

        var result = await bus.InvokeAsync<Result<OperatorNoticePublishedResponse>>(
            new PublishOperatorNoticeCommand(noticeId, userId, request.Reason, HttpContext.GetPlatformOperatorStamp()),
            ct
        );
        return result.IsSuccess ? Ok(result.Value) : Failure(result.Error);
    }

    /// <summary>Vuelve a pedir la firma de la versión vigente a quienes faltan.</summary>
    [HttpPost("remind")]
    [HasPermission(PlatformPermissions.SecurityAttestationsManage)]
    [RateLimit("auth.g.user_manage")]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    [ProducesResponseType<Error>(StatusCodes.Status400BadRequest)]
    [ProducesResponseType<Error>(StatusCodes.Status404NotFound)]
    public async Task<IActionResult> Remind(AttestationReasonRequest request, CancellationToken ct)
    {
        if (!User.TryGetUserId(out var userId))
            return Unauthorized();

        var result = await bus.InvokeAsync<Result>(
            new RemindPendingAttestationsCommand(userId, request.Reason, HttpContext.GetPlatformOperatorStamp()),
            ct
        );
        return result.IsSuccess ? NoContent() : Failure(result.Error);
    }

    /// <summary>Otra persona corrige la ubicación declarada en una firma, con motivo.</summary>
    [HttpPost("{attestationId:guid}/location")]
    [HasPermission(PlatformPermissions.SecurityAttestationsManage)]
    [RequireRecentAuthentication]
    [RateLimit("auth.g.user_manage")]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    [ProducesResponseType<Error>(StatusCodes.Status400BadRequest)]
    [ProducesResponseType<Error>(StatusCodes.Status403Forbidden)]
    [ProducesResponseType<Error>(StatusCodes.Status404NotFound)]
    public async Task<IActionResult> CorrectLocation(
        Guid attestationId,
        CorrectLocationRequest request,
        CancellationToken ct
    )
    {
        if (!User.TryGetUserId(out var userId))
            return Unauthorized();

        var result = await bus.InvokeAsync<Result>(
            new CorrectAttestationLocationCommand(
                attestationId,
                userId,
                request.LocatedInUnitedStates,
                request.Reason,
                HttpContext.GetPlatformOperatorStamp()
            ),
            ct
        );
        return result.IsSuccess ? NoContent() : Failure(result.Error);
    }

    private static readonly HashSet<string> NotFoundCodes =
    [
        OperatorNoticeErrors.NotFound.Code,
        OperatorNoticeErrors.NoneCurrent.Code,
        AttestationErrors.NotFound.Code,
    ];

    private static readonly HashSet<string> ForbiddenCodes =
    [
        OperatorNoticeErrors.SelfPublish.Code,
        AttestationErrors.SelfCorrection.Code,
    ];

    private static readonly HashSet<string> ConflictCodes =
    [
        OperatorNoticeErrors.PublishedIsImmutable.Code,
        AttestationErrors.VersionNotCurrent.Code,
        RemindPendingAttestationsHandler.Disabled.Code,
    ];

    // Códigos propios del aviso; el resto, por la regla común.
    private ObjectResult Failure(Error error) =>
        StatusCode(
            NotFoundCodes.Contains(error.Code) ? StatusCodes.Status404NotFound
                : ForbiddenCodes.Contains(error.Code) ? StatusCodes.Status403Forbidden
                : ConflictCodes.Contains(error.Code) ? StatusCodes.Status409Conflict
                : error.ToHttpStatusCode(),
            error
        );

    // Superficie del token actual (también la consola), igual que AuthController.
    private SessionSurface CurrentSurface() => TokenSurface.Of(User);
}
