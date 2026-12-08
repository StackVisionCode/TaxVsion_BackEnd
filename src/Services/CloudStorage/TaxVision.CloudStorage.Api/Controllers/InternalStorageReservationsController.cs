using BuildingBlocks.ActorTypeAuthorization;
using BuildingBlocks.Results;
using BuildingBlocks.Web.ActorTypeAuthorization;
using BuildingBlocks.Web.RateLimiting;
using BuildingBlocks.Web.Results;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using TaxVision.CloudStorage.Api.Common;
using TaxVision.CloudStorage.Application.Quotas;
using Wolverine;

namespace TaxVision.CloudStorage.Api.Controllers;

public sealed record ReserveStorageRequest(string RequestingService, long Bytes);

/// <summary>
/// De servicio a servicio: aparta espacio de la oficina del token para una operación larga antes de empezarla. El id
/// lo elige quien llama (el de su operación); repetir el pedido ajusta la misma reserva. Confirmar y liberar van por
/// evento, en la transacción de la operación.
/// </summary>
[ApiController]
[Route("internal/storage/reservations")]
[Authorize(Policy = "ServiceOnly")]
[AllowActorTypes(ActorType.Service)]
public sealed class InternalStorageReservationsController(IMessageBus bus) : ControllerBase
{
    [HttpPut("{reservationId:guid}")]
    [RateLimit("cloudstorage.i.upload")]
    [ProducesResponseType<ReserveStorageResponse>(StatusCodes.Status200OK)]
    public async Task<IActionResult> Reserve(
        Guid reservationId,
        [FromBody] ReserveStorageRequest request,
        CancellationToken ct
    )
    {
        if (!User.TryGet(out var tenantId, out _, out _))
            return Unauthorized();

        var result = await bus.InvokeAsync<Result<ReserveStorageResponse>>(
            new ReserveStorageCommand(tenantId, reservationId, request.RequestingService, request.Bytes),
            ct
        );
        return result.IsSuccess ? Ok(result.Value) : StatusCode(result.Error.ToHttpStatusCode(), result.Error);
    }
}
