using BuildingBlocks.ActorTypeAuthorization;
using BuildingBlocks.Authorization;
using BuildingBlocks.Common;
using BuildingBlocks.Results;
using BuildingBlocks.Tenancy;
using BuildingBlocks.Web.ActorTypeAuthorization;
using BuildingBlocks.Web.Platform;
using BuildingBlocks.Web.RateLimiting;
using BuildingBlocks.Web.Results;
using BuildingBlocks.Web.Security;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using TaxVision.Auth.Application.Credentials.Administration;
using TaxVision.Auth.Application.Invitations.Commands;
using TaxVision.Auth.Application.Invitations.Queries;
using TaxVision.Auth.Application.Operators.Commands;
using TaxVision.Auth.Application.Operators.Queries;
using TaxVision.Auth.Domain.Invitations;
using Wolverine;

namespace TaxVision.Auth.Api.Controllers;

/// <summary>
/// Operadores de la oficina de plataforma: alta solo por invitación (V2-F1-L10) y baja, reactivación y roles
/// (V2-F1-L11). Sin lógica: las reglas (rol obligatorio, guardias del Owner, motivo, auditoría) viven en los comandos.
/// </summary>
[ApiController]
[Route("auth/platform/operators")]
[Authorize]
[AllowActorTypes(ActorType.PlatformAdmin)]
public sealed class PlatformOperatorsController(IMessageBus bus) : ControllerBase
{
    public sealed record InviteOperatorRequest(
        string Email,
        string? FirstName,
        string? LastName,
        IReadOnlyList<Guid>? RoleIds,
        string? Reason
    );

    public sealed record RevokeOperatorInvitationRequest(string? Reason);

    public sealed record OperatorReasonRequest(string? Reason);

    public sealed record ChangeOperatorEmailRequest(string? NewEmail, string? Reason);

    public sealed record ChangeOperatorRolesRequest(IReadOnlyList<Guid>? RoleIds, string? Reason);

    [HttpPost("invitations")]
    [HasPermission(PlatformPermissions.OperatorsManage)]
    [RequireRecentAuthentication]
    [RateLimit("auth.g.invitation_manage")]
    [ProducesResponseType<OperatorInvitationResponse>(StatusCodes.Status200OK)]
    [ProducesResponseType<Error>(StatusCodes.Status400BadRequest)]
    [ProducesResponseType<Error>(StatusCodes.Status409Conflict)]
    public async Task<IActionResult> Invite(InviteOperatorRequest request, CancellationToken ct)
    {
        if (!User.TryGetUserId(out var requesterId))
            return Unauthorized();

        var result = await bus.InvokeAsync<Result<OperatorInvitationResponse>>(
            new InviteOperatorCommand(
                requesterId,
                request.Email,
                request.FirstName,
                request.LastName,
                request.RoleIds,
                request.Reason
            ),
            ct
        );
        return result.IsSuccess ? Ok(result.Value) : StatusCode(result.Error.ToHttpStatusCode(), result.Error);
    }

    [HttpGet]
    [HasPermission(PlatformPermissions.OperatorsRead)]
    [RateLimit("auth.f.user_read")]
    [ProducesResponseType<PagedResult<PlatformOperatorResponse>>(StatusCodes.Status200OK)]
    public async Task<IActionResult> List(
        [FromQuery] string? search = null,
        [FromQuery] bool? isActive = null,
        [FromQuery] int page = 1,
        [FromQuery] int size = 20,
        CancellationToken ct = default
    ) =>
        Ok(
            await bus.InvokeAsync<PagedResult<PlatformOperatorResponse>>(
                new ListPlatformOperatorsQuery(page, size, search, isActive),
                ct
            )
        );

    [HttpGet("{userId:guid}")]
    [HasPermission(PlatformPermissions.OperatorsRead)]
    [RateLimit("auth.f.user_read")]
    [ProducesResponseType<PlatformOperatorResponse>(StatusCodes.Status200OK)]
    public async Task<IActionResult> Get(Guid userId, CancellationToken ct)
    {
        var result = await bus.InvokeAsync<Result<PlatformOperatorResponse>>(new GetPlatformOperatorQuery(userId), ct);
        return result.IsSuccess ? Ok(result.Value) : StatusCode(result.Error.ToHttpStatusCode(), result.Error);
    }

    [HttpGet("invitations")]
    [HasPermission(PlatformPermissions.OperatorsRead)]
    [RateLimit("auth.f.invitation_read")]
    [ProducesResponseType<PagedResult<InvitationResponse>>(StatusCodes.Status200OK)]
    public async Task<IActionResult> ListInvitations(
        [FromQuery] InvitationStatus? status = null,
        [FromQuery] int page = 1,
        [FromQuery] int size = 20,
        CancellationToken ct = default
    )
    {
        var result = await bus.InvokeAsync<Result<PagedResult<InvitationResponse>>>(
            new GetInvitationsQuery(PlatformTenant.Id, status, page, size),
            ct
        );
        return result.IsSuccess ? Ok(result.Value) : StatusCode(result.Error.ToHttpStatusCode(), result.Error);
    }

    [HttpPost("invitations/{invitationId:guid}/resend")]
    [HasPermission(PlatformPermissions.OperatorsManage)]
    [RequireRecentAuthentication]
    [RateLimit("auth.g.invitation_manage")]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    [ProducesResponseType<Error>(StatusCodes.Status404NotFound)]
    public async Task<IActionResult> Resend(Guid invitationId, CancellationToken ct)
    {
        if (!User.TryGetUserId(out var requesterId))
            return Unauthorized();

        var result = await bus.InvokeAsync<Result>(new ResendOperatorInvitationCommand(invitationId, requesterId), ct);
        return result.IsSuccess ? NoContent() : StatusCode(result.Error.ToHttpStatusCode(), result.Error);
    }

    [HttpPost("invitations/{invitationId:guid}/revoke")]
    [HasPermission(PlatformPermissions.OperatorsManage)]
    [RequireRecentAuthentication]
    [RateLimit("auth.g.invitation_manage")]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    [ProducesResponseType<Error>(StatusCodes.Status400BadRequest)]
    [ProducesResponseType<Error>(StatusCodes.Status404NotFound)]
    public async Task<IActionResult> Revoke(
        Guid invitationId,
        RevokeOperatorInvitationRequest request,
        CancellationToken ct
    )
    {
        if (!User.TryGetUserId(out var requesterId))
            return Unauthorized();

        var result = await bus.InvokeAsync<Result>(
            new RevokeOperatorInvitationCommand(invitationId, requesterId, request.Reason),
            ct
        );
        return result.IsSuccess ? NoContent() : StatusCode(result.Error.ToHttpStatusCode(), result.Error);
    }

    [HttpPost("{userId:guid}/deactivate")]
    [HasPermission(PlatformPermissions.OperatorsManage)]
    [RequireRecentAuthentication]
    [RateLimit("auth.g.user_manage")]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    [ProducesResponseType<Error>(StatusCodes.Status400BadRequest)]
    [ProducesResponseType<Error>(StatusCodes.Status404NotFound)]
    public Task<IActionResult> Deactivate(Guid userId, OperatorReasonRequest request, CancellationToken ct) =>
        SendAsync(requesterId => new DeactivateOperatorCommand(userId, requesterId, request.Reason), ct);

    [HttpPost("{userId:guid}/reactivate")]
    [HasPermission(PlatformPermissions.OperatorsManage)]
    [RequireRecentAuthentication]
    [RateLimit("auth.g.user_manage")]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    [ProducesResponseType<Error>(StatusCodes.Status400BadRequest)]
    [ProducesResponseType<Error>(StatusCodes.Status404NotFound)]
    public Task<IActionResult> Reactivate(Guid userId, OperatorReasonRequest request, CancellationToken ct) =>
        SendAsync(requesterId => new ReactivateOperatorCommand(userId, requesterId, request.Reason), ct);

    /// <summary>
    /// Cambia el email de otro operador: link al correo nuevo (vence como el link administrativo) y aviso al anterior.
    /// El login no cambia hasta que lo confirma; al confirmar se cierran sus sesiones.
    /// </summary>
    [HttpPost("{userId:guid}/email-change")]
    [HasPermission(PlatformPermissions.OperatorsManage)]
    [RequireRecentAuthentication]
    [RateLimit("auth.n.credential_admin")]
    [ProducesResponseType<OperatorEmailChangeResponse>(StatusCodes.Status200OK)]
    [ProducesResponseType<Error>(StatusCodes.Status400BadRequest)]
    [ProducesResponseType<Error>(StatusCodes.Status403Forbidden)]
    [ProducesResponseType<Error>(StatusCodes.Status404NotFound)]
    [ProducesResponseType<Error>(StatusCodes.Status409Conflict)]
    [ProducesResponseType<Error>(StatusCodes.Status429TooManyRequests)]
    public async Task<IActionResult> ChangeEmail(Guid userId, ChangeOperatorEmailRequest request, CancellationToken ct)
    {
        if (!User.TryGetUserId(out var requesterId))
            return Unauthorized();

        var result = await bus.InvokeAsync<Result<OperatorEmailChangeResponse>>(
            new RequestOperatorEmailChangeCommand(userId, requesterId, request.NewEmail, request.Reason),
            ct
        );
        return result.IsSuccess ? Ok(result.Value) : StatusCode(result.Error.ToHttpStatusCode(), result.Error);
    }

    /// <summary>
    /// Link para que el operador ponga una clave nueva en la consola (D-19: sin autoservicio). Al usarlo se cierran
    /// sus sesiones; el MFA no cambia.
    /// </summary>
    [HttpPost("{userId:guid}/password-reset-link")]
    [HasPermission(PlatformPermissions.OperatorsManage)]
    [RequireRecentAuthentication]
    [RateLimit("auth.n.credential_admin")]
    [ProducesResponseType<ResetLinkIssuedResponse>(StatusCodes.Status200OK)]
    [ProducesResponseType<Error>(StatusCodes.Status400BadRequest)]
    [ProducesResponseType<Error>(StatusCodes.Status403Forbidden)]
    [ProducesResponseType<Error>(StatusCodes.Status404NotFound)]
    [ProducesResponseType<Error>(StatusCodes.Status429TooManyRequests)]
    public async Task<IActionResult> SendPasswordResetLink(
        Guid userId,
        OperatorReasonRequest request,
        CancellationToken ct
    )
    {
        if (!User.TryGetUserId(out var requesterId))
            return Unauthorized();

        var result = await bus.InvokeAsync<Result<ResetLinkIssuedResponse>>(
            new SendOperatorPasswordResetLinkCommand(userId, requesterId, request.Reason),
            ct
        );
        return result.IsSuccess ? Ok(result.Value) : StatusCode(result.Error.ToHttpStatusCode(), result.Error);
    }

    [HttpPut("{userId:guid}/roles")]
    [HasPermission(PlatformPermissions.OperatorsRolesAssign)]
    [RequireRecentAuthentication]
    [RateLimit("auth.g.user_manage")]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    [ProducesResponseType<Error>(StatusCodes.Status400BadRequest)]
    [ProducesResponseType<Error>(StatusCodes.Status404NotFound)]
    public Task<IActionResult> ChangeRoles(Guid userId, ChangeOperatorRolesRequest request, CancellationToken ct) =>
        SendAsync(
            requesterId => new ChangeOperatorRolesCommand(userId, requesterId, request.RoleIds, request.Reason),
            ct
        );

    /// <summary>Revisión de la cuenta de emergencia por otra persona (SEC-04, DV2-05), con motivo.</summary>
    [HttpPost("{userId:guid}/break-glass/review")]
    [HasPermission(PlatformPermissions.SecurityEmergencyApprove)]
    [RequireRecentAuthentication]
    [RateLimit("auth.g.user_manage")]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    [ProducesResponseType<Error>(StatusCodes.Status400BadRequest)]
    [ProducesResponseType<Error>(StatusCodes.Status404NotFound)]
    public async Task<IActionResult> ReviewBreakGlass(Guid userId, OperatorReasonRequest request, CancellationToken ct)
    {
        if (!User.TryGetUserId(out var requesterId))
            return Unauthorized();

        var result = await bus.InvokeAsync<Result>(
            new ReviewBreakGlassAccountCommand(
                userId,
                requesterId,
                request.Reason,
                HttpContext.GetPlatformOperatorStamp()
            ),
            ct
        );
        return result.IsSuccess ? NoContent() : StatusCode(result.Error.ToHttpStatusCode(), result.Error);
    }

    private async Task<IActionResult> SendAsync(Func<Guid, object> command, CancellationToken ct)
    {
        if (!User.TryGetUserId(out var requesterId))
            return Unauthorized();

        var result = await bus.InvokeAsync<Result>(command(requesterId), ct);
        return result.IsSuccess ? NoContent() : StatusCode(result.Error.ToHttpStatusCode(), result.Error);
    }
}
