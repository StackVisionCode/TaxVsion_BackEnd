using BuildingBlocks.ActorTypeAuthorization;
using BuildingBlocks.Authorization;
using BuildingBlocks.Common;
using BuildingBlocks.Results;
using BuildingBlocks.Web.ActorTypeAuthorization;
using BuildingBlocks.Web.RateLimiting;
using BuildingBlocks.Web.Results;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using TaxVision.Scribe.Application.Platform;
using Wolverine;

namespace TaxVision.Scribe.Api.Controllers;

/// <summary>
/// V2-F8-L13: Scribe en lectura para la consola de plataforma. Plantillas y layouts de sistema, logo, matriz de política
/// de remitente y plantillas de una oficina como metadatos (sin asunto ni cuerpo). Las escrituras siguen en sus
/// controladores, con <c>platform.templates.manage</c> para el operador.
/// </summary>
[ApiController]
[Authorize]
[Route("scribe/admin")]
[AllowActorTypes(ActorType.PlatformAdmin)]
public sealed class ScribePlatformAdminController(IMessageBus bus) : ControllerBase
{
    [HttpGet("templates")]
    [HasPermission(PlatformPermissions.ConfigRead)]
    [RateLimit("scribe.f.template_validate")]
    [ProducesResponseType<PagedResult<SystemTemplateSummary>>(StatusCodes.Status200OK)]
    public async Task<IActionResult> SystemTemplates(
        [FromQuery] string? q,
        [FromQuery] int page = 1,
        [FromQuery] int pageSize = 50,
        CancellationToken ct = default
    ) =>
        Ok(
            await bus.InvokeAsync<PagedResult<SystemTemplateSummary>>(
                new ListSystemTemplatesQuery(q, page, pageSize),
                ct
            )
        );

    [HttpGet("templates/{templateId:guid}")]
    [HasPermission(PlatformPermissions.ConfigRead)]
    [RateLimit("scribe.f.template_validate")]
    [ProducesResponseType<SystemTemplateDetail>(StatusCodes.Status200OK)]
    [ProducesResponseType<Error>(StatusCodes.Status404NotFound)]
    public async Task<IActionResult> SystemTemplate(Guid templateId, CancellationToken ct)
    {
        var result = await bus.InvokeAsync<Result<SystemTemplateDetail>>(new GetSystemTemplateQuery(templateId), ct);
        return result.IsSuccess ? Ok(result.Value) : StatusCode(result.Error.ToHttpStatusCode(), result.Error);
    }

    [HttpGet("layouts")]
    [HasPermission(PlatformPermissions.ConfigRead)]
    [RateLimit("scribe.f.template_validate")]
    [ProducesResponseType<IReadOnlyList<SystemLayoutSummary>>(StatusCodes.Status200OK)]
    public async Task<IActionResult> SystemLayouts(CancellationToken ct) =>
        Ok(await bus.InvokeAsync<IReadOnlyList<SystemLayoutSummary>>(new ListSystemLayoutsQuery(), ct));

    [HttpGet("system-assets/header-logo")]
    [HasPermission(PlatformPermissions.ConfigRead)]
    [RateLimit("scribe.f.template_validate")]
    [ProducesResponseType<SystemHeaderLogoResponse>(StatusCodes.Status200OK)]
    public async Task<IActionResult> HeaderLogo(CancellationToken ct) =>
        Ok(await bus.InvokeAsync<SystemHeaderLogoResponse>(new GetSystemHeaderLogoQuery(), ct));

    [HttpGet("sender-policies")]
    [HasPermission(PlatformPermissions.ConfigRead)]
    [RateLimit("scribe.f.template_validate")]
    [ProducesResponseType<IReadOnlyList<SenderPolicyRow>>(StatusCodes.Status200OK)]
    public async Task<IActionResult> SenderPolicies(CancellationToken ct) =>
        Ok(await bus.InvokeAsync<IReadOnlyList<SenderPolicyRow>>(new GetSenderPolicyMatrixQuery(), ct));

    [HttpGet("tenants/{tenantId:guid}/templates")]
    [HasPermission(PlatformPermissions.ContentMetadataRead)]
    [RateLimit("scribe.f.template_validate")]
    [ProducesResponseType<PagedResult<TenantTemplateMetadata>>(StatusCodes.Status200OK)]
    public async Task<IActionResult> TenantTemplates(
        Guid tenantId,
        [FromQuery] int page = 1,
        [FromQuery] int pageSize = 50,
        CancellationToken ct = default
    ) =>
        Ok(
            await bus.InvokeAsync<PagedResult<TenantTemplateMetadata>>(
                new ListTenantTemplatesQuery(tenantId, page, pageSize),
                ct
            )
        );
}
