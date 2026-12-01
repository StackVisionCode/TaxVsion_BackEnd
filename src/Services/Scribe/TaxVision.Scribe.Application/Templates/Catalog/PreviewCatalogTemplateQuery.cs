using BuildingBlocks.Results;
using TaxVision.Scribe.Application.Branding;
using TaxVision.Scribe.Application.Rendering;
using TaxVision.Scribe.Application.Templates.Seed;
using TaxVision.Scribe.Domain.Templates;
using TaxVision.Scribe.Domain.ValueObjects;

namespace TaxVision.Scribe.Application.Templates.Catalog;

/// <summary><c>GET /scribe/templates/catalog/{templateKey}/preview?locale=</c>: ejemplo con la marca guardada.</summary>
public sealed record PreviewCatalogTemplateQuery(Guid TenantId, string TemplateKey, string? Locale);

/// <summary>Solo claves del catálogo de correo; datos de ejemplo fijos, nunca un enlace real.</summary>
public static class PreviewCatalogTemplateHandler
{
    public static async Task<Result<EmailPreviewResponse>> Handle(
        PreviewCatalogTemplateQuery query,
        IEmailRenderer renderer,
        CancellationToken ct
    )
    {
        var seed = NotificationTemplateSeedSource.All.FirstOrDefault(s =>
            s.TemplateKey == query.TemplateKey && GetTemplateCatalogHandler.IsVisibleToOffice(s)
        );
        if (seed is null)
            return Result.Failure<EmailPreviewResponse>(
                new Error("EmailTemplate.NotFound", "The template is not in the email catalog.")
            );

        var language = PreviewEmailBrandingHandler.LanguageOf(query.Locale);
        var rendered = await renderer.RenderCatalogSampleAsync(
            TemplateKey.Create(seed.TemplateKey).Value,
            query.TenantId,
            SampleVariables.For(seed, language),
            language,
            brandOverride: null,
            ct
        );
        return rendered.IsSuccess
            ? Result.Success(EmailPreviewResponse.From(rendered.Value))
            : Result.Failure<EmailPreviewResponse>(rendered.Error);
    }
}
