using BuildingBlocks.Results;
using TaxVision.Scribe.Application.Rendering;
using TaxVision.Scribe.Application.Templates.Catalog;
using TaxVision.Scribe.Application.Templates.Seed;
using TaxVision.Scribe.Domain.Projections;
using TaxVision.Scribe.Domain.Templates;
using TaxVision.Scribe.Domain.ValueObjects;

namespace TaxVision.Scribe.Application.Branding;

/// <summary>Vista previa de la marca de correo con valores sin guardar (04 §4.3). La oficina es la del token.</summary>
public sealed record PreviewEmailBrandingQuery(
    Guid TenantId,
    string? Sample,
    string? Locale,
    TenantEmailBrandValues Brand
);

/// <summary>
/// Pinta una plantilla de ejemplo de la lista cerrada con datos fijos y la marca que viene en el pedido. No guarda
/// nada (la proyección no se toca) y nunca usa un dato real.
/// </summary>
public static class PreviewEmailBrandingHandler
{
    private static readonly Dictionary<string, string> Samples = new(StringComparer.OrdinalIgnoreCase)
    {
        ["documentRequest"] = "task.client_request_created.v1",
        ["appointment"] = "calendar.appointment_scheduled.v1",
        ["signature"] = "sig.invitation.v1",
    };

    public static async Task<Result<EmailPreviewResponse>> Handle(
        PreviewEmailBrandingQuery query,
        IEmailRenderer renderer,
        CancellationToken ct
    )
    {
        if (!Samples.TryGetValue(query.Sample ?? "documentRequest", out var key))
            return Result.Failure<EmailPreviewResponse>(
                new Error(
                    "EmailBranding.UnknownSample",
                    "The sample must be documentRequest, appointment or signature."
                )
            );

        var seed = NotificationTemplateSeedSource.All.First(s =>
            s.TemplateKey == key && s.Channel == TemplateChannel.Email
        );
        var language = LanguageOf(query.Locale);
        var rendered = await renderer.RenderCatalogSampleAsync(
            TemplateKey.Create(key).Value,
            query.TenantId,
            SampleVariables.For(seed, language),
            language,
            query.Brand,
            ct
        );
        return rendered.IsSuccess
            ? Result.Success(EmailPreviewResponse.From(rendered.Value))
            : Result.Failure<EmailPreviewResponse>(rendered.Error);
    }

    internal static string LanguageOf(string? locale) =>
        locale is not null && locale.StartsWith("es", StringComparison.OrdinalIgnoreCase) ? "Es" : "En";
}
