using BuildingBlocks.ActorTypeAuthorization;
using BuildingBlocks.Authorization;
using BuildingBlocks.Results;
using BuildingBlocks.Web.ActorTypeAuthorization;
using BuildingBlocks.Web.RateLimiting;
using BuildingBlocks.Web.Results;
using Microsoft.AspNetCore.Mvc;
using TaxVision.Scribe.Application.Branding;
using TaxVision.Scribe.Domain.Projections;
using Wolverine;

namespace TaxVision.Scribe.Api.Controllers;

/// <summary>
/// SCR-PB: vista previa de la marca de correo con los valores del formulario sin guardar. Devuelve HTML; no persiste
/// nada. La oficina sale del token.
/// </summary>
[ApiController]
[Route("scribe/email-branding")]
[AllowActorTypes(ActorType.TenantEmployee, ActorType.TenantAdmin)]
public sealed class EmailBrandingController(IMessageBus bus) : ControllerBase
{
    private const int SignatureLineMax = 120;
    private const int FooterNoteMax = 300;

    [HttpPost("preview")]
    [HasPermission(TenantBrandingPermissions.Manage)]
    [RateLimit("scribe.j.template_preview")]
    [ProducesResponseType<EmailPreviewResponse>(StatusCodes.Status200OK)]
    public async Task<IActionResult> Preview([FromBody] PreviewEmailBrandingRequest request, CancellationToken ct)
    {
        if (!User.TryGetTenantId(out var tenantId))
            return Forbid();

        var result = await bus.InvokeAsync<Result<EmailPreviewResponse>>(
            new PreviewEmailBrandingQuery(tenantId, request.Sample, request.Locale, ToBrand(request)),
            ct
        );
        return result.IsSuccess ? Ok(result.Value) : StatusCode(result.Error.ToHttpStatusCode(), result.Error);
    }

    // Los textos se acotan aquí; el escape y la validación de color los hace el render.
    private static TenantEmailBrandValues ToBrand(PreviewEmailBrandingRequest r) =>
        new(
            0,
            r.PrimaryColor,
            r.AccentColor,
            r.HeaderStyle ?? "LogoAndName",
            r.ShowPhone,
            r.ShowEmail,
            r.ShowWebsite,
            r.ShowBookingLink,
            r.ShowAddress,
            Limit(r.SignatureLine, SignatureLineMax),
            Limit(r.FooterNote, FooterNoteMax)
        );

    private static string? Limit(string? value, int max) =>
        value is { Length: > 0 } && value.Length > max ? value[..max] : value;
}
