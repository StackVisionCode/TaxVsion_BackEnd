using BuildingBlocks.ActorTypeAuthorization;
using BuildingBlocks.Messaging.CustomerIntegrationEvents;
using BuildingBlocks.Web.ActorTypeAuthorization;
using BuildingBlocks.Web.RateLimiting;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using TaxVision.Signature.Application.Purge;

namespace TaxVision.Signature.Api.Controllers;

/// <summary>
/// PB-07: Customer pregunta, antes de "Delete client", si el cliente tiene solicitudes en legal hold y cuándo firmó
/// su última declaración. Solo tokens de servicio; la oficina sale del token, nunca del pedido.
/// </summary>
[ApiController]
[Route("internal/customer-erasure/customers")]
[Authorize(Policy = "ServiceOnly")]
[AllowActorTypes(ActorType.Service)]
public sealed class InternalCustomerErasureController(ICustomerErasureHoldsReader reader) : ControllerBase
{
    [HttpGet("{customerId:guid}/holds")]
    [RateLimit("signature.f.request_read")]
    [ProducesResponseType<CustomerErasureHoldsResponse>(StatusCodes.Status200OK)]
    public async Task<IActionResult> GetHolds(Guid customerId, CancellationToken ct)
    {
        if (!User.TryGetTenantId(out var tenantId))
            return Unauthorized();

        return Ok(await reader.ReadAsync(tenantId, customerId, ct));
    }
}
