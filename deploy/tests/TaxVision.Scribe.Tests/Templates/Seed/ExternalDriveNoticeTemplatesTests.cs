using Fluid;
using TaxVision.Scribe.Application.Templates.Seed;
using TaxVision.Scribe.Domain.Templates;
using TaxVision.Scribe.Domain.ValueObjects;

namespace TaxVision.Scribe.Tests.Templates.Seed;

/// <summary>
/// F4: correos a los administradores de la oficina cuando External Drive se suspende, faltan 7 días para revocarlo o
/// se revoca. Los manda la plataforma con su marca (<c>system-base</c>), la oficina no los puede sustituir, hablan el
/// idioma de quien lee y el único enlace es <c>/storage</c>: sin enlaces de acceso a la cuenta ni datos de la nube.
/// </summary>
public sealed class ExternalDriveNoticeTemplatesTests
{
    private static readonly FluidParser Parser = new();

    public static TheoryData<string> Keys =>
        [
            "storage.external_drive_suspended.v1",
            "storage.external_drive_grace_ending.v1",
            "storage.external_drive_revoked.v1",
        ];

    private static NotificationTemplateSeed Seed(string eventKey) =>
        Assert.Single(NotificationTemplateSeedSource.All, item => item.EventKey == eventKey);

    [Theory]
    [MemberData(nameof(Keys))]
    public void Each_is_a_branded_system_template_the_office_cannot_replace(string eventKey)
    {
        var seed = Seed(eventKey);

        Assert.Equal("system-base", seed.LayoutKey);
        Assert.Equal(TemplateChannel.Email, seed.Channel);
        Assert.False(seed.Overridable);
        var key = TemplateKey.Create(seed.TemplateKey).Value;
        Assert.True(NotificationTemplateSeedSource.CreateKeyPolicy().IsKnown(key));
        Assert.False(NotificationTemplateSeedSource.CreateKeyPolicy().CanTenantOverride(key));
        Assert.Contains(seed.Variables, variable => variable.Name == "language");
        Assert.Contains(seed.Variables, variable => variable is { Name: "storage_url", Type: VariableType.Url });
        Assert.DoesNotContain(seed.Variables, variable => variable.Name.Contains("email"));
        Assert.DoesNotContain("token", seed.Html, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("password", seed.Html, StringComparison.OrdinalIgnoreCase);
    }

    [Theory]
    [InlineData("storage.external_drive_suspended.v1", "En", "Your office's Google Drive connection is paused")]
    [InlineData("storage.external_drive_suspended.v1", "Es", "Se pausó la conexión de Google Drive de tu oficina")]
    [InlineData("storage.external_drive_grace_ending.v1", "En", "Your office's Google Drive connection ends in 7 days")]
    [InlineData(
        "storage.external_drive_grace_ending.v1",
        "Es",
        "La conexión de Google Drive de tu oficina termina en 7 días"
    )]
    [InlineData("storage.external_drive_revoked.v1", "En", "Your office's Google Drive connection was removed")]
    [InlineData("storage.external_drive_revoked.v1", "Es", "Se quitó la conexión de Google Drive de tu oficina")]
    public void It_speaks_the_language_of_the_reader_and_links_to_storage(
        string eventKey,
        string language,
        string subject
    )
    {
        var seed = Seed(eventKey);
        var context = new TemplateContext();
        foreach (
            var (key, value) in new Dictionary<string, object>
            {
                ["provider_name"] = "Google Drive",
                ["grace_ends_at"] = "Dec 30, 2026",
                ["storage_url"] = "https://acme.taxoffix.io/storage",
                ["product_name"] = "TaxOffix",
                ["language"] = language,
            }
        )
            context.SetValue(key, value);

        var renderedSubject = Parser.Parse(seed.Subject).Render(context, NullEncoder.Default);
        var html = Parser.Parse(seed.Html).Render(context, NullEncoder.Default);

        Assert.Equal(subject, renderedSubject);
        Assert.Contains("https://acme.taxoffix.io/storage", html);
        Assert.DoesNotContain("Your office", language == "Es" ? html : string.Empty);
    }
}
