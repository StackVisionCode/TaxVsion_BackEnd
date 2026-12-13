using BuildingBlocks.ActorTypeAuthorization;
using BuildingBlocks.Results;
using BuildingBlocks.Web.ActorTypeAuthorization;
using BuildingBlocks.Web.RateLimiting;
using BuildingBlocks.Web.Results;
using BuildingBlocks.Web.Security;
using Microsoft.AspNetCore.Mvc;
using TaxVision.Auth.Application.Ownership;
using TaxVision.Auth.Domain.Ownership;
using Wolverine;

namespace TaxVision.Auth.Api.Controllers;

/// <summary>
/// Transferencia de dueño hecha por la oficina (D-32). Solo administradores; el dominio decide quién puede cada paso.
/// Iniciar, aceptar y revertir piden reautenticación reciente. El dueño también rechaza aquí un cambio de dueño
/// registrado por soporte.
/// </summary>
[ApiController]
[Route("auth/ownership")]
[AllowActorTypes(ActorType.TenantAdmin)]
public sealed class OwnershipTransferController(IMessageBus bus) : ControllerBase
{
    public sealed record StartTransferBody(Guid ToUserId);

    [HttpGet]
    [RateLimit("auth.f.user_read")]
    [ProducesResponseType<OwnershipStateResponse>(StatusCodes.Status200OK)]
    public async Task<IActionResult> Get(CancellationToken ct)
    {
        if (!User.TryGetUserId(out var userId) || !User.TryGetTenantId(out var tenantId))
            return Unauthorized();
        return Reply(
            await bus.InvokeAsync<Result<OwnershipStateResponse>>(new GetOwnershipStateQuery(tenantId, userId), ct)
        );
    }

    [HttpPost("transfers")]
    [RequireRecentAuthentication]
    [RateLimit("auth.n.credential_admin")]
    [ProducesResponseType<OwnershipStateResponse>(StatusCodes.Status200OK)]
    [ProducesResponseType<Error>(StatusCodes.Status400BadRequest)]
    [ProducesResponseType<Error>(StatusCodes.Status403Forbidden)]
    [ProducesResponseType<Error>(StatusCodes.Status409Conflict)]
    public async Task<IActionResult> Start(StartTransferBody body, CancellationToken ct)
    {
        if (!User.TryGetUserId(out var userId) || !User.TryGetTenantId(out var tenantId))
            return Unauthorized();
        return Reply(
            await bus.InvokeAsync<Result<OwnershipStateResponse>>(
                new StartOwnershipTransferCommand(tenantId, userId, body.ToUserId),
                ct
            )
        );
    }

    [HttpPost("transfers/{transferId:guid}/accept")]
    [RequireRecentAuthentication]
    [RateLimit("auth.n.credential_admin")]
    [ProducesResponseType<OwnershipStateResponse>(StatusCodes.Status200OK)]
    [ProducesResponseType<Error>(StatusCodes.Status403Forbidden)]
    [ProducesResponseType<Error>(StatusCodes.Status404NotFound)]
    [ProducesResponseType<Error>(StatusCodes.Status409Conflict)]
    public async Task<IActionResult> Accept(Guid transferId, CancellationToken ct)
    {
        if (!User.TryGetUserId(out var userId) || !User.TryGetTenantId(out var tenantId))
            return Unauthorized();
        return Reply(
            await bus.InvokeAsync<Result<OwnershipStateResponse>>(
                new AcceptOwnershipTransferCommand(tenantId, userId, transferId),
                ct
            )
        );
    }

    [HttpPost("transfers/{transferId:guid}/decline")]
    [RateLimit("auth.n.credential_admin")]
    [ProducesResponseType<OwnershipStateResponse>(StatusCodes.Status200OK)]
    [ProducesResponseType<Error>(StatusCodes.Status403Forbidden)]
    [ProducesResponseType<Error>(StatusCodes.Status404NotFound)]
    [ProducesResponseType<Error>(StatusCodes.Status409Conflict)]
    public async Task<IActionResult> Decline(Guid transferId, CancellationToken ct)
    {
        if (!User.TryGetUserId(out var userId) || !User.TryGetTenantId(out var tenantId))
            return Unauthorized();
        return Reply(
            await bus.InvokeAsync<Result<OwnershipStateResponse>>(
                new DeclineOwnershipTransferCommand(tenantId, userId, transferId),
                ct
            )
        );
    }

    [HttpPost("transfers/{transferId:guid}/cancel")]
    [RateLimit("auth.n.credential_admin")]
    [ProducesResponseType<OwnershipStateResponse>(StatusCodes.Status200OK)]
    [ProducesResponseType<Error>(StatusCodes.Status403Forbidden)]
    [ProducesResponseType<Error>(StatusCodes.Status404NotFound)]
    [ProducesResponseType<Error>(StatusCodes.Status409Conflict)]
    public async Task<IActionResult> Cancel(Guid transferId, CancellationToken ct)
    {
        if (!User.TryGetUserId(out var userId) || !User.TryGetTenantId(out var tenantId))
            return Unauthorized();
        return Reply(
            await bus.InvokeAsync<Result<OwnershipStateResponse>>(
                new CancelOwnershipTransferCommand(tenantId, userId, transferId),
                ct
            )
        );
    }

    [HttpPost("transfers/{transferId:guid}/revert")]
    [RequireRecentAuthentication]
    [RateLimit("auth.n.credential_admin")]
    [ProducesResponseType<OwnershipStateResponse>(StatusCodes.Status200OK)]
    [ProducesResponseType<Error>(StatusCodes.Status403Forbidden)]
    [ProducesResponseType<Error>(StatusCodes.Status404NotFound)]
    [ProducesResponseType<Error>(StatusCodes.Status409Conflict)]
    public async Task<IActionResult> Revert(Guid transferId, CancellationToken ct)
    {
        if (!User.TryGetUserId(out var userId) || !User.TryGetTenantId(out var tenantId))
            return Unauthorized();
        return Reply(
            await bus.InvokeAsync<Result<OwnershipStateResponse>>(
                new RevertOwnershipTransferCommand(tenantId, userId, transferId),
                ct
            )
        );
    }

    /// <summary>El dueño actual se opone a un cambio de dueño registrado por soporte de TaxOffix.</summary>
    [HttpPost("support-requests/{requestId:guid}/reject")]
    [RateLimit("auth.n.credential_admin")]
    [ProducesResponseType<OwnershipStateResponse>(StatusCodes.Status200OK)]
    [ProducesResponseType<Error>(StatusCodes.Status403Forbidden)]
    [ProducesResponseType<Error>(StatusCodes.Status404NotFound)]
    [ProducesResponseType<Error>(StatusCodes.Status409Conflict)]
    public async Task<IActionResult> RejectSupportChange(Guid requestId, CancellationToken ct)
    {
        if (!User.TryGetUserId(out var userId) || !User.TryGetTenantId(out var tenantId))
            return Unauthorized();
        return Reply(
            await bus.InvokeAsync<Result<OwnershipStateResponse>>(
                new RejectSupportOwnerChangeCommand(tenantId, userId, requestId),
                ct
            )
        );
    }

    private IActionResult Reply(Result<OwnershipStateResponse> result) =>
        result.IsSuccess ? Ok(result.Value) : OwnershipHttp.Failure(this, result.Error);
}

/// <summary>Códigos propios del cambio de dueño y del soporte de identidad; el resto, por la regla común.</summary>
internal static class OwnershipHttp
{
    private static readonly HashSet<string> NotFoundCodes =
    [
        OwnershipErrors.NotFound.Code,
        IdentitySupportErrors.NotFound.Code,
        IdentitySupportErrors.UserNotFound.Code,
    ];

    private static readonly HashSet<string> ForbiddenCodes =
    [
        OwnershipErrors.NotOwner.Code,
        OwnershipErrors.NotRecipient.Code,
        OwnershipErrors.NotPreviousOwner.Code,
        IdentitySupportErrors.NotCurrentOwner.Code,
        IdentitySupportErrors.OperatorNotAllowed.Code,
        IdentitySupportErrors.SameOperator.Code,
        IdentitySupportErrors.SelfTarget.Code,
        TaxVision.Auth.Application.Platform.Offices.PlatformOfficeErrors.OfficeNotCustomer.Code,
    ];

    private static readonly HashSet<string> ConflictCodes =
    [
        OwnershipErrors.NotPending.Code,
        OwnershipErrors.AlreadyOpen.Code,
        OwnershipErrors.Expired.Code,
        OwnershipErrors.RevertWindowClosed.Code,
        OwnershipErrors.OwnerChanged.Code,
        IdentitySupportErrors.NotPending.Code,
        IdentitySupportErrors.AlreadyPending.Code,
        IdentitySupportErrors.WaitNotOver.Code,
    ];

    public static ObjectResult Failure(ControllerBase controller, Error error) =>
        controller.StatusCode(
            NotFoundCodes.Contains(error.Code) ? StatusCodes.Status404NotFound
                : ForbiddenCodes.Contains(error.Code) ? StatusCodes.Status403Forbidden
                : ConflictCodes.Contains(error.Code) ? StatusCodes.Status409Conflict
                : error.ToHttpStatusCode(),
            error
        );
}
