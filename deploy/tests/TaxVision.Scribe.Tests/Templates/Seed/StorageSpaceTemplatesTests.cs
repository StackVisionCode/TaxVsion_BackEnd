using Fluid;
using TaxVision.Scribe.Application.Templates.Seed;
using TaxVision.Scribe.Domain.ValueObjects;

namespace TaxVision.Scribe.Tests.Templates.Seed;

/// <summary>Correos de espacio de almacenamiento: solo para la oficina, en su idioma y con el único enlace a /storage.</summary>
public sealed class StorageSpaceTemplatesTests
{
    private static readonly FluidParser Parser = new();

    [Theory]
    [InlineData("storage.almost_full.v1", "En", "Your office's storage is almost full", "Available")]
    [InlineData("storage.almost_full.v1", "Es", "El almacenamiento de tu oficina está casi lleno", "Disponible")]
    [InlineData("storage.full.v1", "En", "Your office's storage is full", "Reserved")]
    [InlineData("storage.full.v1", "Es", "El almacenamiento de tu oficina está lleno", "Reservado")]
    [InlineData(
        "storage.files_waiting.v1",
        "En",
        "Some of your office's files are waiting for storage space",
        "Signature files"
    )]
    [InlineData(
        "storage.files_waiting.v1",
        "Es",
        "Algunos archivos de tu oficina esperan espacio de almacenamiento",
        "Archivos de firma"
    )]
    [InlineData(
        "storage.recordings_expiring.v1",
        "En",
        "Recordings waiting for storage space will be deleted soon",
        "Jan 5, 2027"
    )]
    [InlineData(
        "storage.recordings_expiring.v1",
        "Es",
        "Pronto se borrarán grabaciones que esperan espacio",
        "Jan 5, 2027"
    )]
    public void It_speaks_the_language_of_the_reader_and_links_to_storage(
        string eventKey,
        string language,
        string subject,
        string detail
    )
    {
        var (renderedSubject, html) = Render(eventKey, language);

        Assert.Equal(subject, renderedSubject);
        Assert.Contains(detail, html);
        Assert.Contains("https://acme.taxoffix.io/storage", html);
        // Lo que no espera no sale en el correo.
        Assert.DoesNotContain(language == "Es" ? ">Documentos<" : ">Documents<", html);
        if (language == "Es")
            Assert.DoesNotContain("storage", html.Replace("taxoffix.io/storage", string.Empty));
    }

    [Theory]
    [InlineData("storage.almost_full")]
    [InlineData("storage.full")]
    [InlineData("storage.files_waiting")]
    [InlineData("storage.recordings_expiring")]
    public void Each_is_a_system_template_the_office_cannot_replace(string templateKey)
    {
        var seed = Seed(templateKey + ".v1");

        Assert.Equal("system-base", seed.LayoutKey);
        Assert.False(seed.Overridable);
        Assert.False(
            NotificationTemplateSeedSource.CreateKeyPolicy().CanTenantOverride(TemplateKey.Create(templateKey).Value)
        );
    }

    private static NotificationTemplateSeed Seed(string eventKey) =>
        Assert.Single(NotificationTemplateSeedSource.All, item => item.EventKey == eventKey);

    private static (string Subject, string Html) Render(string eventKey, string language)
    {
        var seed = Seed(eventKey);
        var context = new TemplateContext();
        foreach (
            var (key, value) in new Dictionary<string, object>
            {
                ["max_label"] = "5 GB",
                ["used_label"] = "4.8 GB",
                ["reserved_label"] = "0 MB",
                ["available_label"] = "205 MB",
                ["missing_label"] = "12 MB",
                ["signature_count"] = 2,
                ["waiting_since"] = "Dec 7, 2026",
                ["file_count"] = 3,
                ["deletes_at"] = "Jan 5, 2027",
                ["storage_url"] = "https://acme.taxoffix.io/storage",
                ["product_name"] = "TaxOffix",
                ["language"] = language,
            }
        )
            context.SetValue(key, value);
        return (
            Parser.Parse(seed.Subject).Render(context, NullEncoder.Default),
            Parser.Parse(seed.Html).Render(context, NullEncoder.Default)
        );
    }
}
