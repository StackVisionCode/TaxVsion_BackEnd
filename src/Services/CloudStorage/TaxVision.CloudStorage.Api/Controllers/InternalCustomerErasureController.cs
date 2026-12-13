using BuildingBlocks.ActorTypeAuthorization;
using BuildingBlocks.Messaging.CustomerIntegrationEvents;
using BuildingBlocks.Web.ActorTypeAuthorization;
using BuildingBlocks.Web.RateLimiting;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using TaxVision.CloudStorage.Api.Common;
using TaxVision.CloudStorage.Application.Purge;

namespace TaxVision.CloudStorage.Api.Controllers;

/// <summary>
/// PB-07: Customer pregunta, antes de "Delete client", si el cliente tiene archivos en legal hold. Solo tokens de
/// servicio; la oficina sale del token, nunca del pedido.
/// </summary>
[ApiController]
[Route("internal/customer-erasure/customers")]
[Authorize(Policy = "ServiceOnly")]
[AllowActorTypes(ActorType.Service)]
public sealed class InternalCustomerErasureController(ICustomerErasureHoldsReader reader) : ControllerBase
{
    [HttpGet("{customerId:guid}/holds")]
    [RateLimit("cloudstorage.f.admin_read")]
    [ProducesResponseType<CustomerErasureHoldsResponse>(StatusCodes.Status200OK)]
    public async Task<IActionResult> GetHolds(Guid customerId, CancellationToken ct)
    {
        if (!User.TryGet(out var tenantId, out _, out _))
            return Unauthorized();

        var legalHolds = await reader.CountLegalHeldFilesAsync(tenantId, customerId, ct);
        return Ok(new CustomerErasureHoldsResponse(legalHolds, LastReturnSignedAtUtc: null));
    }
}
