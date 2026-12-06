using BuildingBlocks.ActorTypeAuthorization;
using BuildingBlocks.Authorization;
using BuildingBlocks.Web.ActorTypeAuthorization;
using BuildingBlocks.Web.RateLimiting;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using TaxVision.Connectors.Application.Platform;
using Wolverine;

namespace TaxVision.Connectors.Api.Controllers;

/// <summary>
/// Salud de buzones para la consola de plataforma: refresh fallidos, watch caducado y pausa por falta de módulo.
/// Solo metadatos: nunca la dirección ni los tokens. Bajo /connectors: el Gateway solo enruta ese prefijo.
/// </summary>
[ApiController]
[Route("connectors/platform")]
[Authorize]
[AllowActorTypes(ActorType.PlatformAdmin)]
public sealed class MailboxHealthController(IMessageBus bus) : ControllerBase
{
    [HttpGet("mailbox-health")]
    [HasPermission(PlatformPermissions.SystemHealthRead)]
    [RateLimit("connectors.f.accounts_read")]
    [ProducesResponseType<MailboxHealthResponse>(StatusCodes.Status200OK)]
    public async Task<IActionResult> Get(CancellationToken ct) =>
        Ok(await bus.InvokeAsync<MailboxHealthResponse>(new GetMailboxHealthQuery(), ct));

    [HttpGet("tenants/{tenantId:guid}/mailbox-health")]
    [HasPermission(PlatformPermissions.SystemHealthRead)]
    [RateLimit("connectors.f.accounts_read")]
    [ProducesResponseType<TenantMailboxHealthResponse>(StatusCodes.Status200OK)]
    public async Task<IActionResult> GetForTenant(Guid tenantId, CancellationToken ct) =>
        Ok(await bus.InvokeAsync<TenantMailboxHealthResponse>(new GetTenantMailboxHealthQuery(tenantId), ct));
}
