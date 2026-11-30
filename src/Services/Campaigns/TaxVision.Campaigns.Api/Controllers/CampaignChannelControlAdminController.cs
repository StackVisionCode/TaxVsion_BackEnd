using BuildingBlocks.ActorTypeAuthorization;
using BuildingBlocks.Results;
using BuildingBlocks.Web.ActorTypeAuthorization;
using BuildingBlocks.Web.Identity;
using BuildingBlocks.Web.RateLimiting;
using BuildingBlocks.Web.Results;
using Microsoft.AspNetCore.Mvc;
using TaxVision.Campaigns.Api.Requests;
using TaxVision.Campaigns.Application.ChannelControl;
using TaxVision.Campaigns.Application.ChannelControl.Commands;
using TaxVision.Campaigns.Application.ChannelControl.Queries;
using TaxVision.Campaigns.Domain.Campaigns;
using Wolverine;

namespace TaxVision.Campaigns.Api.Controllers;

/// <summary>
/// CMP-019: la plataforma consulta y cambia la restricción del canal Push o In-App de una oficina. Solo PlatformAdmin;
/// la oficina sale de la ruta y quien cambia, del JWT. Bajo el prefijo <c>/campaigns</c> que ya publica el Gateway.
/// </summary>
[ApiController]
[Route("campaigns/admin/tenants/{tenantId:guid}/channels/{channel}/control")]
[AllowActorTypes(ActorType.PlatformAdmin)]
public sealed class CampaignChannelControlAdminController(IMessageBus bus) : ControllerBase
{
    [HttpGet]
    [RateLimit("campaigns.f.get")]
    [ProducesResponseType<CampaignChannelControlResponse>(StatusCodes.Status200OK)]
    public async Task<IActionResult> Get(Guid tenantId, CampaignChannel channel, CancellationToken ct)
    {
        var result = await bus.InvokeAsync<Result<CampaignChannelControlResponse>>(
            new GetCampaignChannelControlQuery(tenantId, channel),
            ct
        );
        return result.IsSuccess ? Ok(result.Value) : StatusCode(result.Error.ToHttpStatusCode(), result.Error);
    }

    [HttpPut]
    [RateLimit("campaigns.g.create")]
    [ProducesResponseType<CampaignChannelControlResponse>(StatusCodes.Status200OK)]
    public async Task<IActionResult> Set(
        Guid tenantId,
        CampaignChannel channel,
        SetChannelControlRequest request,
        CancellationToken ct
    )
    {
        if (!this.TryGetTenantAndUser(out _, out var actorUserId))
            return Unauthorized();

        var result = await bus.InvokeAsync<Result<CampaignChannelControlResponse>>(
            new SetCampaignChannelControlCommand(
                tenantId,
                channel,
                request.State,
                request.ReasonCode,
                request.ReasonNote,
                request.BlockedUntilUtc,
                actorUserId
            ),
            ct
        );
        return result.IsSuccess ? Ok(result.Value) : StatusCode(result.Error.ToHttpStatusCode(), result.Error);
    }
}
