using BuildingBlocks.ActorTypeAuthorization;
using BuildingBlocks.Authorization;
using BuildingBlocks.Common;
using BuildingBlocks.Web.ActorTypeAuthorization;
using BuildingBlocks.Web.RateLimiting;
using Microsoft.AspNetCore.Mvc;
using TaxVision.Postmaster.Application.Sending.Queries.GetSenderStatus;
using Wolverine;

namespace TaxVision.Postmaster.Api.Controllers;

/// <summary>
/// Tarjeta «Sending» del CRM (SCR-PC): derecho de Integrated Email, buzón de envío y recuento de 30 días por motivo.
/// Siempre la oficina del token; bajo el prefijo <c>/postmaster</c> que ya enruta el Gateway.
/// </summary>
[ApiController]
[Route("postmaster/sender-status")]
[AllowActorTypes(ActorType.TenantEmployee, ActorType.TenantAdmin)]
public sealed class SenderStatusController(IMessageBus bus) : ControllerBase
{
    [HttpGet]
    [HasPermission(PostmasterPermissions.MessagesRead)]
    [RateLimit("postmaster.f.messages_read")]
    [ProducesResponseType<SenderStatusDto>(StatusCodes.Status200OK)]
    public async Task<IActionResult> Get(CancellationToken ct)
    {
        if (!User.TryGetTenantId(out var tenantId))
            return Forbid();

        return Ok(await bus.InvokeAsync<SenderStatusDto>(new GetSenderStatusQuery(tenantId, DateTime.UtcNow), ct));
    }
}
