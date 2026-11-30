using Fluid;
using TaxVision.Scribe.Application.Templates.Seed;
using TaxVision.Scribe.Domain.Templates;
using TaxVision.Scribe.Domain.ValueObjects;

namespace TaxVision.Scribe.Tests.Templates.Seed;

/// <summary>
/// F5: correo a los administradores cuando un formulario no pudo enviar una firma automáticamente por falta de cuota.
/// Plantilla del sistema con marca, no sustituible, en el idioma de quien lee; solo el nombre de la solicitud.
/// </summary>
public sealed class SignatureAutoSendBlockedByQuotaTemplateTests
{
    private static readonly FluidParser Parser = new();

    private static NotificationTemplateSeed Seed =>
        Assert.Single(NotificationTemplateSeedSource.All, item => item.EventKey == "sig.auto_send_blocked_by_quota.v1");

    [Fact]
    public void It_is_a_branded_system_template_the_office_cannot_replace()
    {
        var seed = Seed;

        Assert.Equal("system-base", seed.LayoutKey);
        Assert.Equal(TemplateChannel.Email, seed.Channel);
        Assert.False(seed.Overridable);
        var key = TemplateKey.Create(seed.TemplateKey).Value;
        Assert.True(NotificationTemplateSeedSource.CreateKeyPolicy().IsKnown(key));
        Assert.False(NotificationTemplateSeedSource.CreateKeyPolicy().CanTenantOverride(key));
        Assert.Contains(seed.Variables, variable => variable.Name == "language");
        Assert.Contains(seed.Variables, variable => variable is { Name: "resets_at", Type: VariableType.Date });
        Assert.DoesNotContain("token", seed.Html, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("password", seed.Html, StringComparison.OrdinalIgnoreCase);
    }

    [Theory]
    [InlineData("En", "A signature request wasn't sent: no requests left this period", "Open the request")]
    [InlineData(
        "Es",
        "No se envió una solicitud de firma: no quedan solicitudes en este período",
        "Abrir la solicitud"
    )]
    public void It_speaks_the_language_of_the_reader(string language, string subject, string button)
    {
        var context = new TemplateContext();
        foreach (
            var (key, value) in new Dictionary<string, object>
            {
                ["request_title"] = "2025 Tax organizer",
                ["resets_at"] = "Dec 1, 2026",
                ["request_url"] = "https://acme.taxoffix.io/signature/requests/abc",
                ["product_name"] = "TaxOffix",
                ["language"] = language,
            }
        )
            context.SetValue(key, value);

        var renderedSubject = Parser.Parse(Seed.Subject).Render(context, NullEncoder.Default);
        var html = Parser.Parse(Seed.Html).Render(context, NullEncoder.Default);

        Assert.Equal(subject, renderedSubject);
        Assert.Contains("2025 Tax organizer", html);
        Assert.Contains(button, html);
        Assert.Contains("https://acme.taxoffix.io/signature/requests/abc", html);
    }
}
