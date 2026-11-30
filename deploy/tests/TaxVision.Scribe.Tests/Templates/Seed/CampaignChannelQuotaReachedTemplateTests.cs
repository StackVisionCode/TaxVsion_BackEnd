using Fluid;
using TaxVision.Scribe.Application.Templates.Seed;
using TaxVision.Scribe.Domain.Templates;

namespace TaxVision.Scribe.Tests.Templates.Seed;

/// <summary>
/// PB2: correo al dueño y a quien administra campañas cuando se agota la cuota gratuita del mes de Push o In-App. Lo
/// manda la plataforma con su marca, en el idioma de quien lee, sin enlaces de acceso a la cuenta, y la oficina no lo
/// puede sustituir.
/// </summary>
public sealed class CampaignChannelQuotaReachedTemplateTests
{
    private static readonly FluidParser Parser = new();

    private static NotificationTemplateSeed Seed =>
        Assert.Single(
            NotificationTemplateSeedSource.All,
            item => item.EventKey == "campaigns.channel_quota_reached.v1"
        );

    [Fact]
    public void It_is_a_system_template_the_office_cannot_replace()
    {
        var seed = Seed;

        Assert.Equal("campaigns.channel_quota_reached", seed.TemplateKey);
        Assert.Equal("system-base", seed.LayoutKey);
        Assert.Equal(TemplateChannel.Email, seed.Channel);
        Assert.False(seed.Overridable);
        Assert.Contains(seed.Variables, variable => variable.Name == "language");
        Assert.Contains(seed.Variables, variable => variable is { Name: "resets_at", Type: VariableType.Date });
        Assert.DoesNotContain("token", seed.Html, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("password", seed.Html, StringComparison.OrdinalIgnoreCase);
    }

    [Theory]
    [InlineData("En", "Your free push messages for this month are used up", "New campaigns won't send push messages")]
    [InlineData(
        "Es",
        "Se agotaron tus mensajes push gratis de este mes",
        "Las campañas nuevas no enviarán mensajes push"
    )]
    public void It_speaks_the_language_of_the_reader(string language, string subject, string body)
    {
        var context = new TemplateContext();
        foreach (
            var (key, value) in new Dictionary<string, object>
            {
                ["channel_label"] = "push",
                ["limit_label"] = "100,000",
                ["resets_at"] = "Dec 1, 2026",
                ["campaigns_url"] = "https://acme.taxoffix.io/campaigns",
                ["product_name"] = "TaxOffix",
                ["language"] = language,
            }
        )
            context.SetValue(key, value);

        var renderedSubject = Parser.Parse(Seed.Subject).Render(context, NullEncoder.Default);
        var html = Parser.Parse(Seed.Html).Render(context, NullEncoder.Default);

        Assert.Equal(subject, renderedSubject);
        Assert.Contains(body, html);
        Assert.Contains("100,000", html);
        Assert.Contains("https://acme.taxoffix.io/campaigns", html);
    }
}
