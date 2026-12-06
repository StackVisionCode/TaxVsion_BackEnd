using BuildingBlocks.ActorTypeAuthorization;
using BuildingBlocks.Authorization;
using BuildingBlocks.Results;
using BuildingBlocks.Web.ActorTypeAuthorization;
using BuildingBlocks.Web.RateLimiting;
using BuildingBlocks.Web.Results;
using BuildingBlocks.Web.Security;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using TaxVision.Auth.Application.Operators.Commands;
using Wolverine;

namespace TaxVision.Auth.Api.Controllers;

/// <summary>
/// Única puerta del rol Platform Owner (V2-F1-L04): conceder y retirar, con motivo y reautenticación reciente.
/// Solo operadores; las reglas (solo un Owner, nunca a sí mismo, nunca cero Owners) viven en el comando.
/// </summary>
[ApiController]
[Route("auth/platform/operators/{userId:guid}/owner")]
[Authorize]
[AllowActorTypes(ActorType.PlatformAdmin)]
public sealed class PlatformOwnersController(IMessageBus bus) : ControllerBase
{
    public sealed record ChangePlatformOwnerRequest(string? Reason, string? TicketId);

    [HttpPost]
    [HasPermission(PlatformPermissions.OperatorsOwnerAssign)]
    [RequireRecentAuthentication]
    [RateLimit("auth.g.user_manage")]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    [ProducesResponseType<Error>(StatusCodes.Status400BadRequest)]
    [ProducesResponseType<Error>(StatusCodes.Status404NotFound)]
    public Task<IActionResult> Grant(Guid userId, ChangePlatformOwnerRequest request, CancellationToken ct) =>
        ChangeAsync(userId, request, grant: true, ct);

    [HttpPost("revoke")]
    [HasPermission(PlatformPermissions.OperatorsOwnerAssign)]
    [RequireRecentAuthentication]
    [RateLimit("auth.g.user_manage")]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    [ProducesResponseType<Error>(StatusCodes.Status400BadRequest)]
    [ProducesResponseType<Error>(StatusCodes.Status404NotFound)]
    public Task<IActionResult> Revoke(Guid userId, ChangePlatformOwnerRequest request, CancellationToken ct) =>
        ChangeAsync(userId, request, grant: false, ct);

    private async Task<IActionResult> ChangeAsync(
        Guid userId,
        ChangePlatformOwnerRequest request,
        bool grant,
        CancellationToken ct
    )
    {
        if (!User.TryGetUserId(out var requesterId))
            return Unauthorized();

        var result = await bus.InvokeAsync<Result>(
            new ChangePlatformOwnerCommand(userId, requesterId, grant, request.Reason, request.TicketId),
            ct
        );
        return result.IsSuccess ? NoContent() : StatusCode(result.Error.ToHttpStatusCode(), result.Error);
    }
}
