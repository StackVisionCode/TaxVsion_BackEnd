using BuildingBlocks.ActorTypeAuthorization;
using BuildingBlocks.Authorization;
using BuildingBlocks.Results;
using BuildingBlocks.Web.ActorTypeAuthorization;
using BuildingBlocks.Web.Identity;
using BuildingBlocks.Web.Platform;
using BuildingBlocks.Web.RateLimiting;
using BuildingBlocks.Web.Results;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using TaxVision.Tenant.Application.Brands;
using TaxVision.Tenant.Application.Brands.Commands;
using TaxVision.Tenant.Application.Brands.Queries;
using TaxVision.Tenant.Application.Tenants.Platform;
using TaxVision.Tenant.Domain.Brands;
using Wolverine;

namespace TaxVision.Tenant.Api.Controllers;

/// <summary>
/// Marca de una oficina desde la consola (V2-F5-L04). Lee con platform.tenants.read y escribe con
/// platform.tenants.branding.manage; cada escritura queda en la auditoría del operador. La oficina de plataforma o un
/// id desconocido responden 404 antes de tocar nada.
/// </summary>
[ApiController]
[Route("platform/tenants/{tenantId:guid}")]
[Authorize]
[AllowActorTypes(ActorType.PlatformAdmin)]
public sealed class PlatformTenantBrandsController(IMessageBus bus) : ControllerBase
{
    private static readonly HashSet<string> AllowedContentTypes = new(StringComparer.OrdinalIgnoreCase)
    {
        "image/png",
        "image/jpeg",
        "image/svg+xml",
    };

    [HttpGet("brands")]
    [HasPermission(PlatformPermissions.TenantsRead)]
    [RateLimit("tenant.f.branding_read")]
    [ProducesResponseType<TenantBrandsResponse>(StatusCodes.Status200OK)]
    [ProducesResponseType<Error>(StatusCodes.Status404NotFound)]
    public async Task<IActionResult> ListBrands(Guid tenantId, CancellationToken ct)
    {
        if (await MissingOfficeAsync(tenantId, ct) is { } missing)
            return missing;

        var result = await bus.InvokeAsync<Result<TenantBrandsResponse>>(new GetTenantBrandsQuery(tenantId), ct);
        return result.IsSuccess ? Ok(result.Value) : StatusCode(result.Error.ToHttpStatusCode(), result.Error);
    }

    [HttpGet("brands/{surface}")]
    [HasPermission(PlatformPermissions.TenantsRead)]
    [RateLimit("tenant.f.branding_read")]
    [ProducesResponseType<BrandResponse>(StatusCodes.Status200OK)]
    [ProducesResponseType<Error>(StatusCodes.Status400BadRequest)]
    [ProducesResponseType<Error>(StatusCodes.Status404NotFound)]
    public async Task<IActionResult> GetBrand(Guid tenantId, string surface, CancellationToken ct)
    {
        if (await MissingOfficeAsync(tenantId, ct) is { } missing)
            return missing;
        if (!BrandSurfaces.TryParseConfigurable(surface, out var parsedSurface))
            return BadRequest(InvalidSurface);

        var result = await bus.InvokeAsync<Result<BrandResponse>>(new GetTenantBrandQuery(tenantId, parsedSurface), ct);
        return result.IsSuccess ? Ok(result.Value) : StatusCode(result.Error.ToHttpStatusCode(), result.Error);
    }

    [HttpPut("brands/{surface}/colors")]
    [HasPermission(PlatformPermissions.TenantsBrandingManage)]
    [RateLimit("tenant.g.branding_manage")]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    [ProducesResponseType<Error>(StatusCodes.Status400BadRequest)]
    [ProducesResponseType<Error>(StatusCodes.Status404NotFound)]
    public async Task<IActionResult> UpdateColors(
        Guid tenantId,
        string surface,
        [FromBody] UpdateBrandColorsRequest request,
        CancellationToken ct
    )
    {
        if (await MissingOfficeAsync(tenantId, ct) is { } missing)
            return missing;
        if (!BrandSurfaces.TryParseConfigurable(surface, out var parsedSurface))
            return BadRequest(InvalidSurface);

        var result = await bus.InvokeAsync<Result>(
            new UpdateTenantBrandColorsCommand(
                tenantId,
                parsedSurface,
                request.Primary,
                request.Accent,
                HttpContext.GetPlatformOperatorStamp()
            ),
            ct
        );
        return result.IsSuccess ? NoContent() : StatusCode(result.Error.ToHttpStatusCode(), result.Error);
    }

    [HttpDelete("brands/{surface}/colors")]
    [HasPermission(PlatformPermissions.TenantsBrandingManage)]
    [RateLimit("tenant.g.branding_manage")]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    [ProducesResponseType<Error>(StatusCodes.Status400BadRequest)]
    [ProducesResponseType<Error>(StatusCodes.Status404NotFound)]
    public async Task<IActionResult> ResetColors(Guid tenantId, string surface, CancellationToken ct)
    {
        if (await MissingOfficeAsync(tenantId, ct) is { } missing)
            return missing;
        if (!BrandSurfaces.TryParseConfigurable(surface, out var parsedSurface))
            return BadRequest(InvalidSurface);

        var result = await bus.InvokeAsync<Result>(
            new ResetTenantBrandColorsCommand(tenantId, parsedSurface, HttpContext.GetPlatformOperatorStamp()),
            ct
        );
        return result.IsSuccess ? NoContent() : StatusCode(result.Error.ToHttpStatusCode(), result.Error);
    }

    [HttpPut("brands/{surface}/assets/{assetKey}")]
    [HasPermission(PlatformPermissions.TenantsBrandingManage)]
    [RateLimit("tenant.i.logo_upload")]
    [Consumes("multipart/form-data")]
    [RequestSizeLimit(TenantBrand.MaxAssetSizeBytes)]
    [ProducesResponseType<UploadTenantBrandAssetResponse>(StatusCodes.Status202Accepted)]
    [ProducesResponseType<Error>(StatusCodes.Status400BadRequest)]
    [ProducesResponseType<Error>(StatusCodes.Status404NotFound)]
    public async Task<IActionResult> UploadAsset(
        Guid tenantId,
        string surface,
        string assetKey,
        IFormFile file,
        CancellationToken ct
    )
    {
        if (!User.TryGetUserId(out var actorId))
            return Forbid();
        if (await MissingOfficeAsync(tenantId, ct) is { } missing)
            return missing;
        if (!BrandSurfaces.TryParseConfigurable(surface, out var parsedSurface))
            return BadRequest(InvalidSurface);
        if (!BrandAssetKeys.TryParse(assetKey, out var parsedKey))
            return BadRequest(InvalidAssetKey);
        if (file is null || file.Length == 0)
            return BadRequest(new Error("TenantBrand.Asset.File", "File is required."));
        if (!AllowedContentTypes.Contains(file.ContentType))
            return BadRequest(
                new Error(
                    "TenantBrand.Asset.ContentType",
                    "Asset content type must be image/png, image/jpeg, or image/svg+xml."
                )
            );
        if (file.Length > TenantBrand.MaxAssetSizeBytes)
            return BadRequest(
                new Error(
                    "TenantBrand.Asset.SizeBytes",
                    $"Asset size must be at most {TenantBrand.MaxAssetSizeBytes} bytes."
                )
            );

        using var stream = new MemoryStream();
        await file.CopyToAsync(stream, ct);

        var result = await bus.InvokeAsync<Result<UploadTenantBrandAssetResponse>>(
            new UploadTenantBrandAssetCommand(
                tenantId,
                parsedSurface,
                parsedKey,
                actorId,
                stream.ToArray(),
                file.ContentType,
                file.FileName,
                HttpContext.GetPlatformOperatorStamp()
            ),
            ct
        );
        return result.IsSuccess ? Accepted(result.Value) : StatusCode(result.Error.ToHttpStatusCode(), result.Error);
    }

    [HttpDelete("brands/{surface}/assets/{assetKey}")]
    [HasPermission(PlatformPermissions.TenantsBrandingManage)]
    [RateLimit("tenant.g.branding_manage")]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    [ProducesResponseType<Error>(StatusCodes.Status400BadRequest)]
    [ProducesResponseType<Error>(StatusCodes.Status404NotFound)]
    public async Task<IActionResult> RemoveAsset(Guid tenantId, string surface, string assetKey, CancellationToken ct)
    {
        if (await MissingOfficeAsync(tenantId, ct) is { } missing)
            return missing;
        if (!BrandSurfaces.TryParseConfigurable(surface, out var parsedSurface))
            return BadRequest(InvalidSurface);
        if (!BrandAssetKeys.TryParse(assetKey, out var parsedKey))
            return BadRequest(InvalidAssetKey);

        var result = await bus.InvokeAsync<Result>(
            new RemoveTenantBrandAssetCommand(
                tenantId,
                parsedSurface,
                parsedKey,
                HttpContext.GetPlatformOperatorStamp()
            ),
            ct
        );
        return result.IsSuccess ? NoContent() : StatusCode(result.Error.ToHttpStatusCode(), result.Error);
    }

    [HttpPost("brands/{surface}/reset")]
    [HasPermission(PlatformPermissions.TenantsBrandingManage)]
    [RateLimit("tenant.g.branding_manage")]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    [ProducesResponseType<Error>(StatusCodes.Status400BadRequest)]
    [ProducesResponseType<Error>(StatusCodes.Status404NotFound)]
    public async Task<IActionResult> ResetSurface(Guid tenantId, string surface, CancellationToken ct)
    {
        if (await MissingOfficeAsync(tenantId, ct) is { } missing)
            return missing;
        if (!BrandSurfaces.TryParseConfigurable(surface, out var parsedSurface))
            return BadRequest(InvalidSurface);

        var result = await bus.InvokeAsync<Result>(
            new ResetTenantBrandSurfaceCommand(tenantId, parsedSurface, HttpContext.GetPlatformOperatorStamp()),
            ct
        );
        return result.IsSuccess ? NoContent() : StatusCode(result.Error.ToHttpStatusCode(), result.Error);
    }

    [HttpGet("email-branding")]
    [HasPermission(PlatformPermissions.TenantsRead)]
    [RateLimit("tenant.f.branding_read")]
    [ProducesResponseType<OfficeEmailBrandingResponse>(StatusCodes.Status200OK)]
    [ProducesResponseType<Error>(StatusCodes.Status404NotFound)]
    public async Task<IActionResult> GetEmailBranding(Guid tenantId, CancellationToken ct)
    {
        if (await MissingOfficeAsync(tenantId, ct) is { } missing)
            return missing;

        return Ok(await bus.InvokeAsync<OfficeEmailBrandingResponse>(new GetOfficeEmailBrandingQuery(tenantId), ct));
    }

    [HttpPut("email-branding")]
    [HasPermission(PlatformPermissions.TenantsBrandingManage)]
    [RateLimit("tenant.g.branding_manage")]
    [ProducesResponseType<OfficeEmailBrandingResponse>(StatusCodes.Status200OK)]
    [ProducesResponseType<Error>(StatusCodes.Status400BadRequest)]
    [ProducesResponseType<Error>(StatusCodes.Status404NotFound)]
    [ProducesResponseType<Error>(StatusCodes.Status409Conflict)]
    public async Task<IActionResult> UpdateEmailBranding(
        Guid tenantId,
        [FromBody] OfficeEmailBrandingController.OfficeEmailBrandingRequest request,
        CancellationToken ct
    )
    {
        if (!User.TryGetUserId(out var actorId))
            return Forbid();
        if (await MissingOfficeAsync(tenantId, ct) is { } missing)
            return missing;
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
            new UpdateOfficeEmailBrandingCommand(
                tenantId,
                actorId,
                draft,
                request.Version,
                HttpContext.GetPlatformOperatorStamp()
            ),
            ct
        );
        return ToEmailResponse(result);
    }

    [HttpPost("email-branding/reset")]
    [HasPermission(PlatformPermissions.TenantsBrandingManage)]
    [RateLimit("tenant.g.branding_manage")]
    [ProducesResponseType<OfficeEmailBrandingResponse>(StatusCodes.Status200OK)]
    [ProducesResponseType<Error>(StatusCodes.Status404NotFound)]
    public async Task<IActionResult> ResetEmailBranding(Guid tenantId, CancellationToken ct)
    {
        if (!User.TryGetUserId(out var actorId))
            return Forbid();
        if (await MissingOfficeAsync(tenantId, ct) is { } missing)
            return missing;

        var result = await bus.InvokeAsync<Result<OfficeEmailBrandingResponse>>(
            new ResetOfficeEmailBrandingCommand(tenantId, actorId, HttpContext.GetPlatformOperatorStamp()),
            ct
        );
        return ToEmailResponse(result);
    }

    // Solo oficinas cliente: la de plataforma o un id desconocido = 404 y no se escribe nada.
    private async Task<IActionResult?> MissingOfficeAsync(Guid tenantId, CancellationToken ct)
    {
        var office = await bus.InvokeAsync<Result<PlatformTenantDetail>>(new GetPlatformTenantQuery(tenantId), ct);
        return office.IsSuccess ? null : StatusCode(office.Error.ToHttpStatusCode(), office.Error);
    }

    private IActionResult ToEmailResponse(Result<OfficeEmailBrandingResponse> result) =>
        result.IsSuccess ? Ok(result.Value)
        : result.Error.Code == OfficeEmailBrandingErrors.VersionConflict.Code ? Conflict(result.Error)
        : BadRequest(result.Error);

    private static Error InvalidSurface => new("TenantBrand.Surface", "Surface must be one of: Crm, Portal.");

    private static Error InvalidAssetKey => new("TenantBrand.Asset.Key", "Asset key must be one of: Logo, Favicon.");
}
