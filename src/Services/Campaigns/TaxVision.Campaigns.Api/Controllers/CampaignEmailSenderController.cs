using BuildingBlocks.ActorTypeAuthorization;
using BuildingBlocks.Authorization;
using BuildingBlocks.Web.ActorTypeAuthorization;
using BuildingBlocks.Web.Identity;
using BuildingBlocks.Web.RateLimiting;
using Microsoft.AspNetCore.Mvc;
using TaxVision.Campaigns.Application.Settings.EmailSender;
using Wolverine;

namespace TaxVision.Campaigns.Api.Controllers;

/// <summary>
/// CA-08 (D-16): cómo sale el correo de campañas de la oficina y si puede salir. El CRM avisa con el aviso común de
/// "deshabilitado por un ajuste" cuando falta la dirección postal. TenantId del JWT.
/// </summary>
[ApiController]
[Route("campaign-settings/email-sender")]
[AllowActorTypes(ActorType.TenantEmployee, ActorType.TenantAdmin, ActorType.PlatformAdmin)]
public sealed class CampaignEmailSenderController(IMessageBus bus) : ControllerBase
{
    [HttpGet]
    [HasPermission(CampaignsPermissions.View)]
    [RateLimit("campaigns.f.get")]
    [ProducesResponseType<CampaignEmailSenderResponse>(StatusCodes.Status200OK)]
    public async Task<IActionResult> Get(CancellationToken ct)
    {
        if (!this.TryGetTenantAndUser(out var tenantId, out _))
            return Unauthorized();
        return Ok(await bus.InvokeAsync<CampaignEmailSenderResponse>(new GetCampaignEmailSenderQuery(tenantId), ct));
    }
}
