using BuildingBlocks.ActorTypeAuthorization;
using BuildingBlocks.Authorization;
using BuildingBlocks.Web.ActorTypeAuthorization;
using BuildingBlocks.Web.RateLimiting;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using TaxVision.Campaigns.Application.ChannelControl.Queries;
using Wolverine;

namespace TaxVision.Campaigns.Api.Controllers;

/// <summary>
/// V2-F8-L08 (C H-15): la plataforma ve, de todas las oficinas, los canales Push o In-App restringidos hoy. Solo
/// PlatformAdmin, bajo el prefijo <c>/campaigns</c> que ya publica el Gateway. El detalle sigue en
/// <see cref="CampaignChannelControlAdminController"/>.
/// </summary>
[ApiController]
[Route("campaigns/admin/channel-controls")]
[Authorize]
[AllowActorTypes(ActorType.PlatformAdmin)]
public sealed class CampaignChannelBlocksAdminController(IMessageBus bus) : ControllerBase
{
    [HttpGet]
    [HasPermission(PlatformPermissions.ConfigRead)]
    [RateLimit("campaigns.f.get")]
    [ProducesResponseType<IReadOnlyList<ActiveChannelBlockItem>>(StatusCodes.Status200OK)]
    public async Task<IActionResult> List(CancellationToken ct) =>
        Ok(await bus.InvokeAsync<IReadOnlyList<ActiveChannelBlockItem>>(new ListActiveChannelBlocksQuery(), ct));
}
