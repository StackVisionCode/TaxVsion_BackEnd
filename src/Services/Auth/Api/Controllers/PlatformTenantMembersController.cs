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
using TaxVision.Auth.Application.Platform.Offices;
using TaxVision.Auth.Domain.Invitations;
using Wolverine;

namespace TaxVision.Auth.Api.Controllers;

/// <summary>
/// V2-F5-L05: personal e invitaciones de una oficina cliente como metadatos (correo enmascarado, sin IP). Las
/// lecturas son sensibles y quedan auditadas; reenviar o cancelar una invitación pide motivo y lleva el sello.
/// </summary>
[ApiController]
[Route("auth/platform/tenants/{tenantId:guid}")]
[Authorize]
[AllowActorTypes(ActorType.PlatformAdmin)]
public sealed class PlatformTenantMembersController(IMessageBus bus) : ControllerBase
{
    public sealed record InvitationReasonBody(string? Reason);

    [HttpGet("members")]
    [HasPermission(PlatformPermissions.TenantsUsersRead)]
    [RateLimit("auth.f.user_read")]
    [ProducesResponseType<PlatformTenantMembersResponse>(StatusCodes.Status200OK)]
    [ProducesResponseType<Error>(StatusCodes.Status403Forbidden)]
    [ProducesResponseType<Error>(StatusCodes.Status404NotFound)]
    public async Task<IActionResult> Members(Guid tenantId, CancellationToken ct) =>
        Reply(
            await bus.InvokeAsync<Result<PlatformTenantMembersResponse>>(
                new ListTenantMembersQuery(tenantId, HttpContext.GetPlatformOperatorStamp()),
                ct
            )
        );

    [HttpGet("invitations")]
    [HasPermission(PlatformPermissions.TenantsUsersRead)]
    [RateLimit("auth.f.user_read")]
    [ProducesResponseType<PagedResult<PlatformTenantInvitationResponse>>(StatusCodes.Status200OK)]
    [ProducesResponseType<Error>(StatusCodes.Status400BadRequest)]
    [ProducesResponseType<Error>(StatusCodes.Status403Forbidden)]
    [ProducesResponseType<Error>(StatusCodes.Status404NotFound)]
    public async Task<IActionResult> Invitations(
        Guid tenantId,
        [FromQuery] InvitationStatus? status,
        CancellationToken ct,
        [FromQuery] int page = 1,
        [FromQuery] int size = 50
    ) =>
        Reply(
            await bus.InvokeAsync<Result<PagedResult<PlatformTenantInvitationResponse>>>(
                new ListTenantInvitationsQuery(tenantId, status, page, size, HttpContext.GetPlatformOperatorStamp()),
                ct
            )
        );

    [HttpPost("invitations/{invitationId:guid}/resend")]
    [HasPermission(PlatformPermissions.TenantsUsersManage)]
    [RateLimit("auth.g.user_manage")]
    [ProducesResponseType<PlatformTenantInvitationActionResponse>(StatusCodes.Status200OK)]
    [ProducesResponseType<Error>(StatusCodes.Status400BadRequest)]
    [ProducesResponseType<Error>(StatusCodes.Status403Forbidden)]
    [ProducesResponseType<Error>(StatusCodes.Status404NotFound)]
    public async Task<IActionResult> ResendInvitation(
        Guid tenantId,
        Guid invitationId,
        InvitationReasonBody body,
        CancellationToken ct
    )
    {
        if (!User.TryGetUserId(out var userId))
            return Unauthorized();

        return Reply(
            await bus.InvokeAsync<Result<PlatformTenantInvitationActionResponse>>(
                new ResendTenantInvitationCommand(
                    userId,
                    tenantId,
                    invitationId,
                    body.Reason,
                    HttpContext.GetPlatformOperatorStamp()
                ),
                ct
            )
        );
    }

    [HttpPost("invitations/{invitationId:guid}/cancel")]
    [HasPermission(PlatformPermissions.TenantsUsersManage)]
    [RateLimit("auth.g.user_manage")]
    [ProducesResponseType<PlatformTenantInvitationActionResponse>(StatusCodes.Status200OK)]
    [ProducesResponseType<Error>(StatusCodes.Status400BadRequest)]
    [ProducesResponseType<Error>(StatusCodes.Status403Forbidden)]
    [ProducesResponseType<Error>(StatusCodes.Status404NotFound)]
    public async Task<IActionResult> CancelInvitation(
        Guid tenantId,
        Guid invitationId,
        InvitationReasonBody body,
        CancellationToken ct
    )
    {
        if (!User.TryGetUserId(out var userId))
            return Unauthorized();

        return Reply(
            await bus.InvokeAsync<Result<PlatformTenantInvitationActionResponse>>(
                new CancelTenantInvitationCommand(
                    userId,
                    tenantId,
                    invitationId,
                    body.Reason,
                    HttpContext.GetPlatformOperatorStamp()
                ),
                ct
            )
        );
    }

    // Oficina de plataforma: 403; inexistente: 404.
    private IActionResult Reply<T>(Result<T> result) =>
        result.IsSuccess
            ? Ok(result.Value)
            : StatusCode(
                result.Error.Code == PlatformOfficeErrors.OfficeNotCustomer.Code
                    ? StatusCodes.Status403Forbidden
                    : result.Error.ToHttpStatusCode(),
                result.Error
            );
}
