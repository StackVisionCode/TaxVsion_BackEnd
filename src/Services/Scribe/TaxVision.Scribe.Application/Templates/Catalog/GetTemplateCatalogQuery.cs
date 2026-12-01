using TaxVision.Scribe.Application.Templates.Seed;
using TaxVision.Scribe.Domain;
using TaxVision.Scribe.Domain.Templates;

namespace TaxVision.Scribe.Application.Templates.Catalog;

/// <summary><c>GET /scribe/templates/catalog</c>: plantillas de correo de sistema con disparador (solo lectura).</summary>
public sealed record GetTemplateCatalogQuery;

/// <summary>
/// La lista sale del catálogo de código (en memoria, sin paginar) y la versión publicada de una sola lectura. Push y
/// plantillas sin disparador no aparecen; nunca devuelve el HTML fuente.
/// </summary>
public static class GetTemplateCatalogHandler
{
    public static async Task<IReadOnlyList<TemplateCatalogItem>> Handle(
        GetTemplateCatalogQuery query,
        IEmailTemplateRepository templates,
        CancellationToken ct
    )
    {
        var published = (await templates.GetAllPublishedAsync(ct))
            .Where(p => p.Template.Scope == TemplateScope.System)
            .GroupBy(p => p.Template.TemplateKey.Value, StringComparer.Ordinal)
            .ToDictionary(g => g.Key, g => g.First().Version, StringComparer.Ordinal);

        return NotificationTemplateSeedSource
            .All.Where(IsVisibleToOffice)
            .GroupBy(seed => seed.TemplateKey, StringComparer.Ordinal)
            .Select(g => ToItem(g.First(), published.GetValueOrDefault(g.Key)))
            .OrderBy(i => i.Category, StringComparer.Ordinal)
            .ThenBy(i => i.TemplateKey, StringComparer.Ordinal)
            .ToList();
    }

    /// <summary>
    /// Correo con disparador al que le afecta la marca de la oficina. Las de plataforma (<c>SystemOnly</c>: acceso,
    /// seguridad, suscripción) no se muestran: la oficina no puede cambiarlas en nada.
    /// </summary>
    public static bool IsVisibleToOffice(NotificationTemplateSeed seed) =>
        seed.Channel == TemplateChannel.Email
        && seed.SenderPolicy is { } policy
        && policy != SenderPolicy.SystemOnly
        && !NotificationTemplateSeedSource.NotInCatalog.Contains(seed.TemplateKey);

    private static TemplateCatalogItem ToItem(NotificationTemplateSeed seed, EmailTemplateVersion? version)
    {
        var policy = seed.SenderPolicy!.Value;
        return new TemplateCatalogItem(
            seed.TemplateKey,
            $"emailSettings.templateNames.{seed.TemplateKey.Replace('.', '_').Replace('-', '_')}",
            seed.Name,
            TemplateCatalogClassification.CategoryOf(seed.TemplateKey),
            TemplateCatalogClassification.AudienceOf(seed.TemplateKey, policy),
            policy.ToString(),
            seed.Overridable,
            seed.LayoutKey == "tenant-base" ? "office" : "platform",
            version?.VersionNumber,
            version?.PublishedAtUtc
        );
    }
}
