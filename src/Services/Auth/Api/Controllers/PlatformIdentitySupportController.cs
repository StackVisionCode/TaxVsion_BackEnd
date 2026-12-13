using BuildingBlocks.ActorTypeAuthorization;
using BuildingBlocks.Authorization;
using BuildingBlocks.Results;
using BuildingBlocks.Web.ActorTypeAuthorization;
using BuildingBlocks.Web.Platform;
using BuildingBlocks.Web.RateLimiting;
using BuildingBlocks.Web.Security;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using TaxVision.Auth.Application.Ownership;
using TaxVision.Auth.Domain.Ownership;
using Wolverine;

namespace TaxVision.Auth.Api.Controllers;

/// <summary>
/// Acciones de soporte de identidad de la consola (D-31, D-32 paso 3): "Reset two-step verification (support)" y
/// "Change office owner (support)". Registrar, aplicar y cancelar piden <c>tenants.users.manage</c> y MFA reciente
/// (D-34); sobre otro operador, además <c>operators.manage</c> (lo mira el caso de uso). Lo aplica otro operador, nunca
/// el que lo registró, y solo pasada la espera. Todo queda en la auditoría de plataforma y en la de la oficina.
/// </summary>
[ApiController]
[Route("auth/platform/identity-support")]
[Authorize]
[AllowActorTypes(ActorType.PlatformAdmin)]
public sealed class PlatformIdentitySupportController(IMessageBus bus) : ControllerBase
{
    public sealed record MfaResetBody(Guid TargetUserId, string? TicketNumber, string? Reason);

    public sealed record OwnerChangeBody(Guid TenantId, Guid NewOwnerUserId, string? TicketNumber, string? Reason);

    public sealed record CancelBody(string? Reason);

    public sealed record UpdatePolicyBody(
        int MfaResetWaitHours,
        int OwnerChangeWaitDays,
        int TransferAcceptDays,
        int TransferRevertDays,
        string? Reason
    );

    [HttpGet("requests")]
    [HasPermission(PlatformPermissions.TenantsUsersRead)]
    [RateLimit("auth.f.user_read")]
    [ProducesResponseType<IReadOnlyList<IdentitySupportRequestResponse>>(StatusCodes.Status200OK)]
    public async Task<IActionResult> List(
        [FromQuery] IdentitySupportRequestStatus? status,
        [FromQuery] Guid? tenantId,
        [FromQuery] Guid? userId,
        CancellationToken ct
    ) =>
        Ok(
            await bus.InvokeAsync<IReadOnlyList<IdentitySupportRequestResponse>>(
                new ListIdentitySupportRequestsQuery(status, tenantId, userId),
                ct
            )
        );

    [HttpPost("requests/mfa-reset")]
    [HasPermission(PlatformPermissions.TenantsUsersManage)]
    [RequireRecentAuthentication(Minutes = 10)]
    [RateLimit("auth.g.user_manage")]
    [ProducesResponseType<IdentitySupportRequestResponse>(StatusCodes.Status200OK)]
    [ProducesResponseType<Error>(StatusCodes.Status400BadRequest)]
    [ProducesResponseType<Error>(StatusCodes.Status403Forbidden)]
    [ProducesResponseType<Error>(StatusCodes.Status404NotFound)]
    [ProducesResponseType<Error>(StatusCodes.Status409Conflict)]
    public async Task<IActionResult> RequestMfaReset(MfaResetBody body, CancellationToken ct)
    {
        if (!User.TryGetUserId(out var userId))
            return Unauthorized();
        return Reply(
            await bus.InvokeAsync<Result<IdentitySupportRequestResponse>>(
                new RequestSupportMfaResetCommand(
                    userId,
                    body.TargetUserId,
                    body.TicketNumber,
                    body.Reason,
                    HttpContext.GetPlatformOperatorStamp()
                ),
                ct
            )
        );
    }

    [HttpPost("requests/owner-change")]
    [HasPermission(PlatformPermissions.TenantsUsersManage)]
    [RequireRecentAuthentication(Minutes = 10)]
    [RateLimit("auth.g.user_manage")]
    [ProducesResponseType<IdentitySupportRequestResponse>(StatusCodes.Status200OK)]
    [ProducesResponseType<Error>(StatusCodes.Status400BadRequest)]
    [ProducesResponseType<Error>(StatusCodes.Status403Forbidden)]
    [ProducesResponseType<Error>(StatusCodes.Status404NotFound)]
    [ProducesResponseType<Error>(StatusCodes.Status409Conflict)]
    public async Task<IActionResult> RequestOwnerChange(OwnerChangeBody body, CancellationToken ct)
    {
        if (!User.TryGetUserId(out var userId))
            return Unauthorized();
        return Reply(
            await bus.InvokeAsync<Result<IdentitySupportRequestResponse>>(
                new RequestSupportOwnerChangeCommand(
                    userId,
                    body.TenantId,
                    body.NewOwnerUserId,
                    body.TicketNumber,
                    body.Reason,
                    HttpContext.GetPlatformOperatorStamp()
                ),
                ct
            )
        );
    }

    [HttpPost("requests/{requestId:guid}/apply")]
    [HasPermission(PlatformPermissions.TenantsUsersManage)]
    [RequireRecentAuthentication(Minutes = 10)]
    [RateLimit("auth.g.user_manage")]
    [ProducesResponseType<IdentitySupportRequestResponse>(StatusCodes.Status200OK)]
    [ProducesResponseType<Error>(StatusCodes.Status400BadRequest)]
    [ProducesResponseType<Error>(StatusCodes.Status403Forbidden)]
    [ProducesResponseType<Error>(StatusCodes.Status404NotFound)]
    [ProducesResponseType<Error>(StatusCodes.Status409Conflict)]
    public async Task<IActionResult> Apply(Guid requestId, CancellationToken ct)
    {
        if (!User.TryGetUserId(out var userId))
            return Unauthorized();
        return Reply(
            await bus.InvokeAsync<Result<IdentitySupportRequestResponse>>(
                new ApplyIdentitySupportRequestCommand(userId, requestId, HttpContext.GetPlatformOperatorStamp()),
                ct
            )
        );
    }

    [HttpPost("requests/{requestId:guid}/cancel")]
    [HasPermission(PlatformPermissions.TenantsUsersManage)]
    [RequireRecentAuthentication(Minutes = 10)]
    [RateLimit("auth.g.user_manage")]
    [ProducesResponseType<IdentitySupportRequestResponse>(StatusCodes.Status200OK)]
    [ProducesResponseType<Error>(StatusCodes.Status400BadRequest)]
    [ProducesResponseType<Error>(StatusCodes.Status403Forbidden)]
    [ProducesResponseType<Error>(StatusCodes.Status404NotFound)]
    [ProducesResponseType<Error>(StatusCodes.Status409Conflict)]
    public async Task<IActionResult> Cancel(Guid requestId, CancelBody body, CancellationToken ct)
    {
        if (!User.TryGetUserId(out var userId))
            return Unauthorized();
        return Reply(
            await bus.InvokeAsync<Result<IdentitySupportRequestResponse>>(
                new CancelIdentitySupportRequestCommand(
                    userId,
                    requestId,
                    body.Reason,
                    HttpContext.GetPlatformOperatorStamp()
                ),
                ct
            )
        );
    }

    [HttpGet("policy")]
    [HasPermission(PlatformPermissions.ConfigRead)]
    [RateLimit("auth.g.onboarding_admin_manage")]
    [ProducesResponseType<IdentitySupportPolicyView>(StatusCodes.Status200OK)]
    public async Task<IActionResult> GetPolicy(CancellationToken ct)
    {
        var result = await bus.InvokeAsync<Result<IdentitySupportPolicyView>>(new GetIdentitySupportPolicyQuery(), ct);
        return result.IsSuccess ? Ok(result.Value) : OwnershipHttp.Failure(this, result.Error);
    }

    [HttpPut("policy")]
    [HasPermission(PlatformPermissions.SecurityMfaPolicyManage)]
    [RequireRecentAuthentication(Minutes = 10)]
    [RateLimit("auth.g.onboarding_admin_manage")]
    [ProducesResponseType<IdentitySupportPolicyView>(StatusCodes.Status200OK)]
    [ProducesResponseType<Error>(StatusCodes.Status400BadRequest)]
    public async Task<IActionResult> UpdatePolicy(UpdatePolicyBody body, CancellationToken ct)
    {
        if (!User.TryGetUserId(out var userId))
            return Unauthorized();
        var result = await bus.InvokeAsync<Result<IdentitySupportPolicyView>>(
            new UpdateIdentitySupportPolicyCommand(
                body.MfaResetWaitHours,
                body.OwnerChangeWaitDays,
                body.TransferAcceptDays,
                body.TransferRevertDays,
                body.Reason,
                userId,
                HttpContext.GetPlatformOperatorStamp()
            ),
            ct
        );
        return result.IsSuccess ? Ok(result.Value) : OwnershipHttp.Failure(this, result.Error);
    }

    private IActionResult Reply(Result<IdentitySupportRequestResponse> result) =>
        result.IsSuccess ? Ok(result.Value) : OwnershipHttp.Failure(this, result.Error);
}
