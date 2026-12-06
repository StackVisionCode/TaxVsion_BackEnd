using BuildingBlocks.ActorTypeAuthorization;
using BuildingBlocks.Authorization;
using BuildingBlocks.Results;
using BuildingBlocks.Web.ActorTypeAuthorization;
using BuildingBlocks.Web.Identity;
using BuildingBlocks.Web.RateLimiting;
using BuildingBlocks.Web.Results;
using Microsoft.AspNetCore.Mvc;
using TaxVision.Tenant.Api.Common;
using TaxVision.Tenant.Application.Brands;
using TaxVision.Tenant.Application.Brands.Commands;
using TaxVision.Tenant.Application.Brands.Queries;
using TaxVision.Tenant.Domain.Brands;
using Wolverine;

namespace TaxVision.Tenant.Api.Controllers;

/// <summary>
/// SCR-PB: marca de correo de la oficina (cabecera, colores, pie y firma). El logo del correo es la superficie
/// <c>email</c> de <c>/tenants/{tenantId}/brands</c>. El {tenantId} de la ruta tiene que ser el del token, también para
/// un operador (V2-F5-L04); la consola usa platform/tenants/{tenantId}/email-branding. Bajo el prefijo <c>/tenants</c>.
/// </summary>
[ApiController]
[Route("tenants/{tenantId:guid}/email-branding")]
[AllowActorTypes(ActorType.TenantEmployee, ActorType.TenantAdmin, ActorType.PlatformAdmin)]
public sealed class OfficeEmailBrandingController(IMessageBus bus) : ControllerBase
{
    public sealed record OfficeEmailBrandingRequest(
        long Version,
        string? PrimaryColor,
        string? AccentColor,
        string? HeaderStyle,
        bool ShowPhone,
        bool ShowEmail,
        bool ShowWebsite,
        bool ShowBookingLink,
        bool ShowAddress,
        string? SignatureLine,
        string? FooterNote
    );

    [HttpGet]
    [HasPermission(TenantBrandingPermissions.Manage)]
    [RateLimit("tenant.f.branding_read")]
    [ProducesResponseType<OfficeEmailBrandingResponse>(StatusCodes.Status200OK)]
    public async Task<IActionResult> Get(Guid tenantId, CancellationToken ct)
    {
        if (!this.IsOwnTenant(tenantId))
            return Forbid();

        return Ok(await bus.InvokeAsync<OfficeEmailBrandingResponse>(new GetOfficeEmailBrandingQuery(tenantId), ct));
    }

    [HttpPut]
    [HasPermission(TenantBrandingPermissions.Manage)]
    [RateLimit("tenant.g.branding_manage")]
    [ProducesResponseType<OfficeEmailBrandingResponse>(StatusCodes.Status200OK)]
    public async Task<IActionResult> Update(
        Guid tenantId,
        [FromBody] OfficeEmailBrandingRequest request,
        CancellationToken ct
    )
    {
        if (!this.IsOwnTenant(tenantId) || !User.TryGetUserId(out var actorId))
            return Forbid();
        if (
            !Enum.TryParse<EmailHeaderStyle>(
                request.HeaderStyle ?? nameof(EmailHeaderStyle.LogoAndName),
                true,
                out var style
            )
        )
            return BadRequest(new Error("EmailBranding.InvalidHeaderStyle", "Unknown header style."));

        var draft = new OfficeEmailBrandingDraft(
            request.PrimaryColor,
            request.AccentColor,
            style,
            request.ShowPhone,
            request.ShowEmail,
            request.ShowWebsite,
            request.ShowBookingLink,
            request.ShowAddress,
            request.SignatureLine,
            request.FooterNote
        );
        var result = await bus.InvokeAsync<Result<OfficeEmailBrandingResponse>>(
            new UpdateOfficeEmailBrandingCommand(tenantId, actorId, draft, request.Version),
            ct
        );
        return ToResponse(result);
    }

    [HttpPost("reset")]
    [HasPermission(TenantBrandingPermissions.Manage)]
    [RateLimit("tenant.g.branding_manage")]
    [ProducesResponseType<OfficeEmailBrandingResponse>(StatusCodes.Status200OK)]
    public async Task<IActionResult> Reset(Guid tenantId, CancellationToken ct)
    {
        if (!this.IsOwnTenant(tenantId) || !User.TryGetUserId(out var actorId))
            return Forbid();

        var result = await bus.InvokeAsync<Result<OfficeEmailBrandingResponse>>(
            new ResetOfficeEmailBrandingCommand(tenantId, actorId),
            ct
        );
        return ToResponse(result);
    }

    // El conflicto de versión es 409 (el CRM ofrece recargar); el resto de validaciones, 400.
    private IActionResult ToResponse(Result<OfficeEmailBrandingResponse> result) =>
        result.IsSuccess ? Ok(result.Value)
        : result.Error.Code == OfficeEmailBrandingErrors.VersionConflict.Code ? Conflict(result.Error)
        : BadRequest(result.Error);
}
