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
using TaxVision.Auth.Application.Platform.Incidents;
using TaxVision.Auth.Application.Platform.Offices;
using TaxVision.Auth.Application.Platform.Security;
using TaxVision.Auth.Domain.Platform;
using Wolverine;

namespace TaxVision.Auth.Api.Controllers;

/// <summary>
/// Contención de incidentes (V2-F3-L03): cortar todas las sesiones de una oficina cliente. Pide
/// incident.contain (solo llega por una concesión de emergencia activa), reautenticación y la concesión para esa
/// misma oficina. Queda en la auditoría con el sello del operador. V2-F5-L07: corte de un usuario a pedido de la
/// oficina, con sessions.revoke, motivo y reautenticación.
/// </summary>
[ApiController]
[Route("auth/platform/tenants/{tenantId:guid}/sessions")]
[Authorize]
[AllowActorTypes(ActorType.PlatformAdmin)]
public sealed class PlatformTenantSessionsController(IMessageBus bus) : ControllerBase
{
    public sealed record RevokeAllBody(string? Reason, Guid GrantId);

    public sealed record RevokeUserBody(string? Reason);

    [HttpPost("revoke-all")]
    [HasPermission(PlatformPermissions.SecurityIncidentContain)]
    [RequireRecentAuthentication]
    [RateLimit("auth.g.user_manage")]
    [ProducesResponseType<RevokeTenantSessionsResponse>(StatusCodes.Status200OK)]
    [ProducesResponseType<Error>(StatusCodes.Status400BadRequest)]
    [ProducesResponseType<Error>(StatusCodes.Status403Forbidden)]
    [ProducesResponseType<Error>(StatusCodes.Status404NotFound)]
    public async Task<IActionResult> RevokeAll(Guid tenantId, RevokeAllBody body, CancellationToken ct)
    {
        if (!User.TryGetUserId(out var userId))
            return Unauthorized();

        var result = await bus.InvokeAsync<Result<RevokeTenantSessionsResponse>>(
            new RevokeTenantSessionsCommand(
                userId,
                tenantId,
                body.GrantId,
                body.Reason,
                HttpContext.GetPlatformOperatorStamp()
            ),
            ct
        );
        return result.IsSuccess ? Ok(result.Value) : Failure(result.Error);
    }

    [HttpPost("users/{userId:guid}/revoke")]
    [HasPermission(PlatformPermissions.SecuritySessionsRevoke)]
    [RequireRecentAuthentication]
    [RateLimit("auth.g.user_manage")]
    [ProducesResponseType<RevokeUserSessionsByOperatorResponse>(StatusCodes.Status200OK)]
    [ProducesResponseType<Error>(StatusCodes.Status400BadRequest)]
    [ProducesResponseType<Error>(StatusCodes.Status403Forbidden)]
    [ProducesResponseType<Error>(StatusCodes.Status404NotFound)]
    public async Task<IActionResult> RevokeUser(Guid tenantId, Guid userId, RevokeUserBody body, CancellationToken ct)
    {
        if (!User.TryGetUserId(out var operatorId))
            return Unauthorized();

        var result = await bus.InvokeAsync<Result<RevokeUserSessionsByOperatorResponse>>(
            new RevokeUserSessionsByOperatorCommand(
                operatorId,
                tenantId,
                userId,
                body.Reason,
                HttpContext.GetPlatformOperatorStamp()
            ),
            ct
        );
        return result.IsSuccess ? Ok(result.Value) : Failure(result.Error);
    }

    // Sin concesión para esta oficina u oficina de plataforma: 403; oficina inexistente: 404.
    private ObjectResult Failure(Error error) =>
        StatusCode(
            error.Code == EmergencyGrantErrors.OfficeNotFound.Code ? StatusCodes.Status404NotFound
                : error.Code == EmergencyGrantErrors.ScopeMismatch.Code
                || error.Code == EmergencyGrantErrors.OfficeNotCustomer.Code
                || error.Code == PlatformOfficeErrors.OfficeNotCustomer.Code
                    ? StatusCodes.Status403Forbidden
                : error.ToHttpStatusCode(),
            error
        );
}
