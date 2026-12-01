using BuildingBlocks.ActorTypeAuthorization;
using BuildingBlocks.Authorization;
using BuildingBlocks.Results;
using BuildingBlocks.Web.ActorTypeAuthorization;
using BuildingBlocks.Web.RateLimiting;
using BuildingBlocks.Web.Results;
using Microsoft.AspNetCore.Mvc;
using TaxVision.Scribe.Application.Branding;
using TaxVision.Scribe.Application.Templates.Catalog;
using Wolverine;

namespace TaxVision.Scribe.Api.Controllers;

/// <summary>
/// «Email templates» del CRM (SCR-PB): catálogo de solo lectura de las plantillas de correo de la plataforma y su
/// vista previa con datos de ejemplo y la marca de la oficina del token. Sin crear, editar ni borrar.
/// </summary>
[ApiController]
[Route("scribe/templates/catalog")]
[AllowActorTypes(ActorType.TenantEmployee, ActorType.TenantAdmin)]
public sealed class TemplateCatalogController(IMessageBus bus) : ControllerBase
{
    [HttpGet]
    [HasPermission(ScribePermissions.TemplatesRead)]
    [RateLimit("scribe.f.template_validate")]
    [ProducesResponseType<IReadOnlyList<TemplateCatalogItem>>(StatusCodes.Status200OK)]
    public async Task<IActionResult> List(CancellationToken ct) =>
        Ok(await bus.InvokeAsync<IReadOnlyList<TemplateCatalogItem>>(new GetTemplateCatalogQuery(), ct));

    [HttpGet("{templateKey}/preview")]
    [HasPermission(ScribePermissions.TemplatesRead)]
    [RateLimit("scribe.j.template_preview")]
    [ProducesResponseType<EmailPreviewResponse>(StatusCodes.Status200OK)]
    public async Task<IActionResult> Preview(string templateKey, [FromQuery] string? locale, CancellationToken ct)
    {
        if (!User.TryGetTenantId(out var tenantId))
            return Forbid();

        var result = await bus.InvokeAsync<Result<EmailPreviewResponse>>(
            new PreviewCatalogTemplateQuery(tenantId, templateKey, locale),
            ct
        );
        return result.IsSuccess ? Ok(result.Value) : StatusCode(result.Error.ToHttpStatusCode(), result.Error);
    }
}
