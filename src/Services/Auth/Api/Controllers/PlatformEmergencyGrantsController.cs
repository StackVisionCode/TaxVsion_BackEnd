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
using TaxVision.Auth.Application.Platform.EmergencyGrants;
using TaxVision.Auth.Domain.Platform;
using Wolverine;

namespace TaxVision.Auth.Api.Controllers;

/// <summary>
/// Concesión de emergencia de dos personas (DV2-05). Pedir, ver y soltar la propia piden tenants.read (pedir, además,
/// operador activo con MFA); aprobar, rechazar y revocar piden emergency.approve y reautenticación. Toda escritura queda
/// en la auditoría con el sello del operador.
/// </summary>
[ApiController]
[Route("auth/platform/emergency-grants")]
[Authorize]
[AllowActorTypes(ActorType.PlatformAdmin)]
public sealed class PlatformEmergencyGrantsController(IMessageBus bus) : ControllerBase
{
    public sealed record RequestGrantBody(
        Guid TargetTenantId,
        Guid IncidentId,
        int DurationMinutes,
        string? Reason,
        string? TicketId
    );

    public sealed record GrantReasonBody(string? Reason);

    [HttpGet]
    [HasPermission(PlatformPermissions.TenantsRead)]
    [RateLimit("auth.f.user_read")]
    [ProducesResponseType<IReadOnlyList<EmergencyGrantResponse>>(StatusCodes.Status200OK)]
    public async Task<IActionResult> List([FromQuery] EmergencyAccessGrantStatus? status, CancellationToken ct) =>
        Ok(await bus.InvokeAsync<IReadOnlyList<EmergencyGrantResponse>>(new ListEmergencyGrantsQuery(status), ct));

    [HttpGet("{grantId:guid}")]
    [HasPermission(PlatformPermissions.TenantsRead)]
    [RateLimit("auth.f.user_read")]
    [ProducesResponseType<EmergencyGrantResponse>(StatusCodes.Status200OK)]
    [ProducesResponseType<Error>(StatusCodes.Status404NotFound)]
    public async Task<IActionResult> Get(Guid grantId, CancellationToken ct) =>
        Reply(await bus.InvokeAsync<Result<EmergencyGrantResponse>>(new GetEmergencyGrantQuery(grantId), ct));

    [HttpPost]
    [HasPermission(PlatformPermissions.TenantsRead)]
    [RateLimit("auth.g.user_manage")]
    [ProducesResponseType<EmergencyGrantResponse>(StatusCodes.Status200OK)]
    [ProducesResponseType<Error>(StatusCodes.Status400BadRequest)]
    [ProducesResponseType<Error>(StatusCodes.Status403Forbidden)]
    [ProducesResponseType<Error>(StatusCodes.Status409Conflict)]
    public async Task<IActionResult> Create(RequestGrantBody body, CancellationToken ct)
    {
        if (!User.TryGetUserId(out var userId))
            return Unauthorized();

        return Reply(
            await bus.InvokeAsync<Result<EmergencyGrantResponse>>(
                new RequestEmergencyGrantCommand(
                    userId,
                    body.TargetTenantId,
                    body.IncidentId,
                    body.DurationMinutes,
                    body.Reason,
                    body.TicketId,
                    HttpContext.GetPlatformOperatorStamp()
                ),
                ct
            )
        );
    }

    [HttpPost("{grantId:guid}/approve")]
    [HasPermission(PlatformPermissions.SecurityEmergencyApprove)]
    [RequireRecentAuthentication]
    [RateLimit("auth.g.user_manage")]
    [ProducesResponseType<EmergencyGrantResponse>(StatusCodes.Status200OK)]
    [ProducesResponseType<Error>(StatusCodes.Status400BadRequest)]
    [ProducesResponseType<Error>(StatusCodes.Status403Forbidden)]
    [ProducesResponseType<Error>(StatusCodes.Status404NotFound)]
    [ProducesResponseType<Error>(StatusCodes.Status409Conflict)]
    public async Task<IActionResult> Approve(Guid grantId, GrantReasonBody body, CancellationToken ct)
    {
        if (!User.TryGetUserId(out var userId))
            return Unauthorized();

        return Reply(
            await bus.InvokeAsync<Result<EmergencyGrantResponse>>(
                new ApproveEmergencyGrantCommand(grantId, userId, body.Reason, HttpContext.GetPlatformOperatorStamp()),
                ct
            )
        );
    }

    [HttpPost("{grantId:guid}/reject")]
    [HasPermission(PlatformPermissions.SecurityEmergencyApprove)]
    [RequireRecentAuthentication]
    [RateLimit("auth.g.user_manage")]
    [ProducesResponseType<EmergencyGrantResponse>(StatusCodes.Status200OK)]
    [ProducesResponseType<Error>(StatusCodes.Status400BadRequest)]
    [ProducesResponseType<Error>(StatusCodes.Status403Forbidden)]
    [ProducesResponseType<Error>(StatusCodes.Status404NotFound)]
    [ProducesResponseType<Error>(StatusCodes.Status409Conflict)]
    public async Task<IActionResult> Reject(Guid grantId, GrantReasonBody body, CancellationToken ct)
    {
        if (!User.TryGetUserId(out var userId))
            return Unauthorized();

        return Reply(
            await bus.InvokeAsync<Result<EmergencyGrantResponse>>(
                new RejectEmergencyGrantCommand(grantId, userId, body.Reason, HttpContext.GetPlatformOperatorStamp()),
                ct
            )
        );
    }

    [HttpPost("{grantId:guid}/revoke")]
    [HasPermission(PlatformPermissions.SecurityEmergencyApprove)]
    [RequireRecentAuthentication]
    [RateLimit("auth.g.user_manage")]
    [ProducesResponseType<EmergencyGrantResponse>(StatusCodes.Status200OK)]
    [ProducesResponseType<Error>(StatusCodes.Status400BadRequest)]
    [ProducesResponseType<Error>(StatusCodes.Status403Forbidden)]
    [ProducesResponseType<Error>(StatusCodes.Status404NotFound)]
    [ProducesResponseType<Error>(StatusCodes.Status409Conflict)]
    public async Task<IActionResult> Revoke(Guid grantId, GrantReasonBody body, CancellationToken ct)
    {
        if (!User.TryGetUserId(out var userId))
            return Unauthorized();

        return Reply(
            await bus.InvokeAsync<Result<EmergencyGrantResponse>>(
                new RevokeEmergencyGrantCommand(grantId, userId, body.Reason, HttpContext.GetPlatformOperatorStamp()),
                ct
            )
        );
    }

    /// <summary>Quien la pidió la suelta antes de vencer, con motivo. No pide emergency.approve.</summary>
    [HttpPost("{grantId:guid}/release")]
    [HasPermission(PlatformPermissions.TenantsRead)]
    [RateLimit("auth.g.user_manage")]
    [ProducesResponseType<EmergencyGrantResponse>(StatusCodes.Status200OK)]
    [ProducesResponseType<Error>(StatusCodes.Status400BadRequest)]
    [ProducesResponseType<Error>(StatusCodes.Status403Forbidden)]
    [ProducesResponseType<Error>(StatusCodes.Status404NotFound)]
    [ProducesResponseType<Error>(StatusCodes.Status409Conflict)]
    public async Task<IActionResult> Release(Guid grantId, GrantReasonBody body, CancellationToken ct)
    {
        if (!User.TryGetUserId(out var userId))
            return Unauthorized();

        return Reply(
            await bus.InvokeAsync<Result<EmergencyGrantResponse>>(
                new ReleaseEmergencyGrantCommand(grantId, userId, body.Reason, HttpContext.GetPlatformOperatorStamp()),
                ct
            )
        );
    }

    private static readonly HashSet<string> ForbiddenCodes =
    [
        EmergencyGrantErrors.RequesterNotAllowed.Code,
        EmergencyGrantErrors.SelfApproval.Code,
        EmergencyGrantErrors.ApproverNotAllowed.Code,
        EmergencyGrantErrors.SelfRevocation.Code,
        EmergencyGrantErrors.NotRequester.Code,
        AttestationErrors.Required.Code,
        AttestationErrors.OutsideUnitedStates.Code,
    ];

    private static readonly HashSet<string> ConflictCodes =
    [
        EmergencyGrantErrors.AlreadyOpen.Code,
        EmergencyGrantErrors.NotPending.Code,
        EmergencyGrantErrors.NotActive.Code,
        EmergencyGrantErrors.Expired.Code,
        EmergencyGrantErrors.IncidentNotOpen.Code,
    ];

    private IActionResult Reply(Result<EmergencyGrantResponse> result) =>
        result.IsSuccess ? Ok(result.Value) : Failure(result.Error);

    // Códigos propios de la concesión; el resto, por la regla común.
    private ObjectResult Failure(Error error) =>
        StatusCode(
            error.Code == EmergencyGrantErrors.NotFound.Code ? StatusCodes.Status404NotFound
                : ForbiddenCodes.Contains(error.Code) ? StatusCodes.Status403Forbidden
                : ConflictCodes.Contains(error.Code) ? StatusCodes.Status409Conflict
                : error.ToHttpStatusCode(),
            error
        );
}
