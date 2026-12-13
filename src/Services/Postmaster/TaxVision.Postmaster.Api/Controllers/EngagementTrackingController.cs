using BuildingBlocks.ActorTypeAuthorization;
using BuildingBlocks.Authorization;
using BuildingBlocks.Common;
using BuildingBlocks.Web.ActorTypeAuthorization;
using BuildingBlocks.Web.RateLimiting;
using Microsoft.AspNetCore.Mvc;
using TaxVision.Postmaster.Application.Engagement;
using Wolverine;

namespace TaxVision.Postmaster.Api.Controllers;

/// <summary>
/// D-56 (CA-12): interruptor de la oficina para guardar aperturas y clics de sus correos. Encendido por defecto.
/// Cambiarlo pide <c>postmaster.suppression.write</c>: decide qué se guarda de los destinatarios.
/// </summary>
[ApiController]
[Route("postmaster/engagement-tracking")]
[AllowActorTypes(ActorType.TenantEmployee, ActorType.TenantAdmin)]
public sealed class EngagementTrackingController(IMessageBus bus, TimeProvider clock) : ControllerBase
{
    public sealed record SetEngagementTrackingRequest(bool Enabled);

    [HttpGet]
    [HasPermission(PostmasterPermissions.MessagesRead)]
    [RateLimit("postmaster.f.messages_read")]
    [ProducesResponseType<EngagementTrackingDto>(StatusCodes.Status200OK)]
    public async Task<IActionResult> Get(CancellationToken ct)
    {
        if (!User.TryGetTenantId(out var tenantId))
            return Forbid();
        return Ok(await bus.InvokeAsync<EngagementTrackingDto>(new GetEngagementTrackingQuery(tenantId), ct));
    }

    [HttpPut]
    [HasPermission(PostmasterPermissions.SuppressionWrite)]
    [RateLimit("postmaster.g.suppression_manage")]
    [ProducesResponseType<EngagementTrackingDto>(StatusCodes.Status200OK)]
    public async Task<IActionResult> Set(SetEngagementTrackingRequest request, CancellationToken ct)
    {
        if (!User.TryGetTenantId(out var tenantId) || !User.TryGetUserId(out var userId))
            return Forbid();
        return Ok(
            await bus.InvokeAsync<EngagementTrackingDto>(
                new SetEngagementTrackingCommand(tenantId, userId, request.Enabled, clock.GetUtcNow().UtcDateTime),
                ct
            )
        );
    }
}
