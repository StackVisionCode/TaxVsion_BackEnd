using BuildingBlocks.ActorTypeAuthorization;
using BuildingBlocks.Authorization;
using BuildingBlocks.Common;
using BuildingBlocks.Results;
using BuildingBlocks.Web.ActorTypeAuthorization;
using BuildingBlocks.Web.Platform;
using BuildingBlocks.Web.RateLimiting;
using BuildingBlocks.Web.Results;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using TaxVision.Customer.Application.Platform;
using Wolverine;

namespace TaxVision.Customer.Api.Controllers;

/// <summary>
/// V2-F5-L06: ficha de una oficina en la consola. Solo conteos y la auditoría de revelados como metadatos; nunca datos
/// de los clientes. La oficina sale de la ruta (el token es del operador).
/// </summary>
[ApiController]
[Route("customers/admin/tenants/{tenantId:guid}")]
[Authorize]
[AllowActorTypes(ActorType.PlatformAdmin)]
public sealed class CustomerAdminController(IMessageBus bus) : ControllerBase
{
    [HttpGet("summary")]
    [HasPermission(PlatformPermissions.TenantsUsageRead)]
    [RateLimit("customer.f.list")]
    [ProducesResponseType<CustomerTenantSummaryResponse>(StatusCodes.Status200OK)]
    public async Task<IActionResult> GetSummary(Guid tenantId, CancellationToken ct) =>
        Ok(await bus.InvokeAsync<CustomerTenantSummaryResponse>(new GetCustomerTenantSummaryQuery(tenantId), ct));

    /// <summary>Lectura sensible: queda en la auditoría de plataforma.</summary>
    [HttpGet("reveal-audit")]
    [HasPermission(PlatformPermissions.TenantsAuditRead)]
    [RateLimit("customer.f.list")]
    [ProducesResponseType<PagedResult<CustomerRevealAuditEntryResponse>>(StatusCodes.Status200OK)]
    [ProducesResponseType<Error>(StatusCodes.Status400BadRequest)]
    public async Task<IActionResult> ListRevealAudit(
        Guid tenantId,
        [FromQuery] int page = 1,
        [FromQuery] int size = 50,
        CancellationToken ct = default
    )
    {
        var result = await bus.InvokeAsync<Result<PagedResult<CustomerRevealAuditEntryResponse>>>(
            new ListCustomerRevealAuditQuery(tenantId, page, size, HttpContext.GetPlatformOperatorStamp()),
            ct
        );
        if (result.IsFailure)
            return StatusCode(result.Error.ToHttpStatusCode(), result.Error);
        Response.Headers.CacheControl = "no-store";
        return Ok(result.Value);
    }
}
