using BuildingBlocks.ActorTypeAuthorization;
using BuildingBlocks.Authorization;
using BuildingBlocks.Results;
using BuildingBlocks.Web.ActorTypeAuthorization;
using BuildingBlocks.Web.Identity;
using BuildingBlocks.Web.Platform;
using BuildingBlocks.Web.RateLimiting;
using BuildingBlocks.Web.Results;
using BuildingBlocks.Web.Security;
using BuildingBlocks.Web.Tenancy;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using TaxVision.Campaigns.Api.Idempotency;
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
[PlatformTenantRouteGuard]
[Route("campaigns/admin/tenants/{tenantId:guid}/channels/{channel}/control")]
[Authorize]
[AllowActorTypes(ActorType.PlatformAdmin)]
public sealed class CampaignChannelControlAdminController(IMessageBus bus) : ControllerBase
{
    [HttpGet]
    [HasPermission(PlatformPermissions.ConfigRead)]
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

    /// <summary>Exige reautenticación reciente y <c>reasonNote</c> de 10 a 500 caracteres (motivo del operador). Acepta <c>Idempotency-Key</c>.</summary>
    [HttpPut]
    [HasPermission(PlatformPermissions.TenantsChannelsManage)]
    [RequireRecentAuthentication(Minutes = 10)]
    [RateLimit("campaigns.g.create")]
    [AdminIdempotent]
    [ProducesResponseType<CampaignChannelControlResponse>(StatusCodes.Status200OK)]
    public async Task<IActionResult> Set(
        Guid tenantId,
        CampaignChannel channel,
        [FromBody] SetChannelControlRequest request,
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
                actorUserId,
                HttpContext.GetPlatformOperatorStamp()
            ),
            ct
        );
        return result.IsSuccess ? Ok(result.Value) : StatusCode(result.Error.ToHttpStatusCode(), result.Error);
    }
}
