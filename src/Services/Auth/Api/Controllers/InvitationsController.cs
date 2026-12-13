using BuildingBlocks.ActorTypeAuthorization;
using BuildingBlocks.Common;
using BuildingBlocks.Results;
using BuildingBlocks.Web.ActorTypeAuthorization;
using BuildingBlocks.Web.RateLimiting;
using BuildingBlocks.Web.Results;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using TaxVision.Auth.Api.Common;
using TaxVision.Auth.Application.Invitations.Commands;
using TaxVision.Auth.Application.Invitations.Queries;
using TaxVision.Auth.Application.Users;
using TaxVision.Auth.Domain.Invitations;
using TaxVision.Auth.Domain.Roles;
using TaxVision.Auth.Domain.Users;
using Wolverine;

namespace TaxVision.Auth.Api.Controllers;

[ApiController]
[Route("auth/invitations")]
public sealed class InvitationsController(IMessageBus bus) : ControllerBase
{
    [HttpPost]
    [HasPermission(PermissionCatalog.UsersInvite)]
    // users.invite es delegable y declara TenantEmployee: el gate cerrado lo volvía inusable.
    // Quién puede invitar A QUIÉN lo sigue decidiendo CreateInvitationHandler.CanInvite, y
    // invitar a un administrador además exige roles.manage efectiva.
    // PC-02: un operador usa auth/platform, con sello y motivo.
    [AllowActorTypes(ActorType.TenantEmployee, ActorType.TenantAdmin)]
    [RateLimit("auth.g.invitation_manage")]
    [ProducesResponseType<CreateInvitationResponse>(StatusCodes.Status201Created)]
    [ProducesResponseType<Error>(StatusCodes.Status400BadRequest)]
    public async Task<IActionResult> Create(CreateInvitationRequest request, CancellationToken ct)
    {
        if (!User.TryGetUserId(out var userId))
            return Unauthorized();

        var result = await bus.InvokeAsync<Result<CreateInvitationResponse>>(
            new CreateInvitationCommand(
                userId,
                request.TenantId,
                request.Email,
                request.ActorType,
                request.CustomerId,
                request.RoleIds
            ),
            ct
        );

        return result.IsSuccess
            ? Created($"/auth/invitations/{result.Value.InvitationId}", result.Value)
            : StatusCode(result.Error.ToHttpStatusCode(), result.Error);
    }

    [HttpGet]
    [HasPermission(PermissionCatalog.UsersInvite)]
    [AllowActorTypes(ActorType.TenantEmployee, ActorType.TenantAdmin, ActorType.PlatformAdmin)]
    [RateLimit("auth.f.invitation_read")]
    [ProducesResponseType<PagedResult<InvitationResponse>>(StatusCodes.Status200OK)]
    public async Task<IActionResult> GetInvitations(
        [FromQuery] InvitationStatus? status = null,
        [FromQuery] int page = 1,
        [FromQuery] int size = 20,
        [FromQuery] Guid? customerId = null,
        CancellationToken ct = default
    )
    {
        if (!User.TryGetTenantId(out var tenantId))
            return Unauthorized();

        var result = await bus.InvokeAsync<Result<PagedResult<InvitationResponse>>>(
            new GetInvitationsQuery(tenantId, status, page, size, customerId),
            ct
        );

        return result.IsSuccess ? Ok(result.Value) : StatusCode(result.Error.ToHttpStatusCode(), result.Error);
    }

    [HttpPost("accept")]
    [AllowAnonymous]
    [RateLimitExempt(
        "Anónimo (canje de invitación por token) — protegido por ILoginThrottler.GetInvitationAcceptRetryAfterAsync (Fase 18.4), un mecanismo de dominio separado del RateLimit HTTP."
    )]
    [ProducesResponseType<UserResponse>(StatusCodes.Status200OK)]
    [ProducesResponseType<Error>(StatusCodes.Status400BadRequest)]
    public async Task<IActionResult> Accept(AcceptInvitationCommand command, CancellationToken ct)
    {
        var result = await bus.InvokeAsync<Result<UserResponse>>(command, ct);

        return result.IsSuccess ? Ok(result.Value) : StatusCode(result.Error.ToHttpStatusCode(), result.Error);
    }

    /// <summary>Validación ANÓNIMA por token para la página de aceptar invitación: devuelve el estado
    /// (Pending/Accepted/Expired/Cancelled/Invalid) y la oficina del token, para pintar el branding correcto
    /// y bloquear el formulario si la invitación ya no es hábil. Solo lee — no consume ni muta el token.</summary>
    [HttpGet("validate")]
    [AllowAnonymous]
    [RateLimitExempt(
        "Anónimo, solo lectura por token de alta entropía (no enumerable). Devuelve únicamente lo que quien tiene el token ya conoce (email destinatario, oficina y, en el portal, el nombre con que la oficina lo invitó); no muta ni consume la invitación."
    )]
    [ProducesResponseType<InvitationValidationResponse>(StatusCodes.Status200OK)]
    public async Task<IActionResult> Validate([FromQuery] string token, CancellationToken ct)
    {
        var result = await bus.InvokeAsync<Result<InvitationValidationResponse>>(
            new ValidateInvitationQuery(token),
            ct
        );

        return result.IsSuccess ? Ok(result.Value) : StatusCode(result.Error.ToHttpStatusCode(), result.Error);
    }

    [HttpPost("{invitationId:guid}/resend")]
    [HasPermission(PermissionCatalog.UsersInvite)]
    // users.invite es delegable y declara TenantEmployee: el gate cerrado lo volvía inusable.
    // Quién puede invitar A QUIÉN lo sigue decidiendo CreateInvitationHandler.CanInvite, y
    // invitar a un administrador además exige roles.manage efectiva.
    // PC-02: un operador usa auth/platform, con sello y motivo.
    [AllowActorTypes(ActorType.TenantEmployee, ActorType.TenantAdmin)]
    [RateLimit("auth.g.invitation_manage")]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    [ProducesResponseType<Error>(StatusCodes.Status400BadRequest)]
    public async Task<IActionResult> Resend(Guid invitationId, CancellationToken ct)
    {
        if (!User.TryGetUserId(out var userId) || !User.TryGetTenantId(out var tenantId))
            return Unauthorized();

        var result = await bus.InvokeAsync<Result>(new ResendInvitationCommand(invitationId, userId, tenantId), ct);

        return result.IsSuccess ? NoContent() : StatusCode(result.Error.ToHttpStatusCode(), result.Error);
    }

    [HttpPost("{invitationId:guid}/cancel")]
    [HasPermission(PermissionCatalog.UsersInvite)]
    // users.invite es delegable y declara TenantEmployee: el gate cerrado lo volvía inusable.
    // Quién puede invitar A QUIÉN lo sigue decidiendo CreateInvitationHandler.CanInvite, y
    // invitar a un administrador además exige roles.manage efectiva.
    // PC-02: un operador usa auth/platform, con sello y motivo.
    [AllowActorTypes(ActorType.TenantEmployee, ActorType.TenantAdmin)]
    [RateLimit("auth.g.invitation_manage")]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    [ProducesResponseType<Error>(StatusCodes.Status400BadRequest)]
    public async Task<IActionResult> Cancel(Guid invitationId, CancellationToken ct)
    {
        if (!User.TryGetUserId(out var userId))
            return Unauthorized();

        var result = await bus.InvokeAsync<Result>(new CancelInvitationCommand(invitationId, userId), ct);

        return result.IsSuccess ? NoContent() : StatusCode(result.Error.ToHttpStatusCode(), result.Error);
    }
}

public sealed record CreateInvitationRequest(
    Guid TenantId,
    string Email,
    UserActorType ActorType,
    Guid? CustomerId,
    IReadOnlyList<Guid>? RoleIds = null
);
