using BuildingBlocks.ActorTypeAuthorization;
using BuildingBlocks.Authorization;
using BuildingBlocks.Results;
using BuildingBlocks.Web.ActorTypeAuthorization;
using BuildingBlocks.Web.Identity;
using BuildingBlocks.Web.Platform;
using BuildingBlocks.Web.RateLimiting;
using BuildingBlocks.Web.Security;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using TaxVision.Subscription.Api.Idempotency;
using TaxVision.Subscription.Application.Catalog.Capabilities;
using Wolverine;

namespace TaxVision.Subscription.Api.Controllers.Admin;

/// <summary>
/// Interruptor de capacidades ("Coming soon"): lista, vista previa del impacto, pausar y reanudar. El historial sale
/// de la auditoría de catálogo con <c>entityType=Capability</c>. Solo PlatformAdmin.
/// </summary>
[ApiController]
[Route("admin/subscription/capabilities")]
[Authorize]
[AllowActorTypes(ActorType.PlatformAdmin)]
public sealed class CapabilitiesAdminController(IMessageBus bus) : ControllerBase
{
    [HttpGet]
    [HasPermission(PlatformPermissions.CatalogRead)]
    [RateLimit("subscription.g.admin_manage")]
    [ProducesResponseType<IReadOnlyList<CapabilityAdminItem>>(StatusCodes.Status200OK)]
    public async Task<IActionResult> List(CancellationToken ct) =>
        Ok(await bus.InvokeAsync<IReadOnlyList<CapabilityAdminItem>>(new ListCapabilitiesQuery(), ct));

    /// <summary>Qué pasaría al pausar o reanudar la capacidad. No cambia nada.</summary>
    [HttpPost("preview")]
    [HasPermission(PlatformPermissions.QuotaPolicyManage)]
    [RateLimit("subscription.g.admin_manage")]
    [ProducesResponseType<CapabilityImpactPreview>(StatusCodes.Status200OK)]
    public async Task<IActionResult> Preview([FromBody] CapabilityKeyRequest request, CancellationToken ct)
    {
        var result = await bus.InvokeAsync<Result<CapabilityImpactPreview>>(
            new PreviewCapabilityChangeQuery(request.Key ?? string.Empty),
            ct
        );
        return result.IsSuccess ? Ok(result.Value) : CatalogErrors.ToResponse(this, result.Error);
    }

    /// <summary>Pausa la capacidad para todas las oficinas. Exige motivo y reautenticación reciente.</summary>
    [HttpPost("pause")]
    [HasPermission(PlatformPermissions.QuotaPolicyManage)]
    [RequireRecentAuthentication(Minutes = 10)]
    [AdminIdempotent]
    [RateLimit("subscription.g.admin_manage")]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    public async Task<IActionResult> Pause([FromBody] CapabilityChangeRequest request, CancellationToken ct)
    {
        if (!this.TryGetTenantAndUser(out _, out var userId))
            return Unauthorized();

        var result = await bus.InvokeAsync<Result>(
            new PauseCapabilityCommand(
                request.Key ?? string.Empty,
                request.Reason,
                userId,
                HttpContext.GetPlatformOperatorStamp()
            ),
            ct
        );
        return result.IsSuccess ? NoContent() : CatalogErrors.ToResponse(this, result.Error);
    }

    /// <summary>Vuelve a dejar disponible la capacidad. Exige motivo y reautenticación reciente.</summary>
    [HttpPost("resume")]
    [HasPermission(PlatformPermissions.QuotaPolicyManage)]
    [RequireRecentAuthentication(Minutes = 10)]
    [AdminIdempotent]
    [RateLimit("subscription.g.admin_manage")]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    public async Task<IActionResult> Resume([FromBody] CapabilityChangeRequest request, CancellationToken ct)
    {
        if (!this.TryGetTenantAndUser(out _, out var userId))
            return Unauthorized();

        var result = await bus.InvokeAsync<Result>(
            new ResumeCapabilityCommand(
                request.Key ?? string.Empty,
                request.Reason,
                userId,
                HttpContext.GetPlatformOperatorStamp()
            ),
            ct
        );
        return result.IsSuccess ? NoContent() : CatalogErrors.ToResponse(this, result.Error);
    }
}

public sealed record CapabilityKeyRequest(string? Key);

public sealed record CapabilityChangeRequest(string? Key, string? Reason);
