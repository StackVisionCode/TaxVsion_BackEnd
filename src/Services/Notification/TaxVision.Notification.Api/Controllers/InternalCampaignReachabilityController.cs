using BuildingBlocks.ActorTypeAuthorization;
using BuildingBlocks.Results;
using BuildingBlocks.Web.ActorTypeAuthorization;
using BuildingBlocks.Web.RateLimiting;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using TaxVision.Notification.Application.Campaigns.Reachability;
using Wolverine;

namespace TaxVision.Notification.Api.Controllers;

/// <summary>
/// M2M-only (PD1): Campaigns pregunta, para la vista previa, a qué clientes de la oficina les llegaría Push e In-App.
/// La oficina sale del token de servicio, nunca del cuerpo. Bloqueado en el Gateway por el segmento <c>internal</c>.
/// </summary>
[ApiController]
[Route("internal/notifications/campaign-reachability")]
[Authorize(Policy = "ServiceOnly")]
[AllowActorTypes(ActorType.Service)]
public sealed class InternalCampaignReachabilityController(IMessageBus bus) : ControllerBase
{
    /// <param name="CustomerIds">Hasta 500 clientes por llamada.</param>
    /// <param name="Purpose"><c>OfficeUpdate</c> o <c>Promotion</c>; sin valor cuenta como promoción.</param>
    /// <param name="DeviceMaxIdleDays">Frescura de dispositivos de la política (1–90; 30 si no viene).</param>
    public sealed record CampaignReachabilityRequest(
        IReadOnlyList<Guid>? CustomerIds,
        string? Purpose,
        int? DeviceMaxIdleDays
    );

    [HttpPost]
    [RateLimitExempt("M2M ServiceOnly — lo invoca Campaigns en la vista previa; nunca expuesto al Gateway.")]
    [ProducesResponseType<CampaignReachabilityResponse>(StatusCodes.Status200OK)]
    [ProducesResponseType<Error>(StatusCodes.Status400BadRequest)]
    public async Task<IActionResult> Check(CampaignReachabilityRequest request, CancellationToken ct)
    {
        if (!User.TryGetTenantId(out var tenantId) || tenantId == Guid.Empty)
            return Forbid();

        var result = await bus.InvokeAsync<Result<CampaignReachabilityResponse>>(
            new GetCampaignReachabilityQuery(
                tenantId,
                request.CustomerIds ?? [],
                request.Purpose,
                request.DeviceMaxIdleDays
            ),
            ct
        );
        return result.IsSuccess ? Ok(result.Value) : BadRequest(result.Error);
    }
}
