using Fluid;
using TaxVision.Scribe.Application.Templates.Seed;
using TaxVision.Scribe.Domain.Templates;

namespace TaxVision.Scribe.Tests.Templates.Seed;

/// <summary>
/// SP-37: correo a los operadores cuando Auth registra una alerta de seguridad. Dice qué pasó, cuántas veces y en qué
/// ventana, y enlaza las alertas en la consola. En inglés y en español.
/// </summary>
public sealed class PlatformSecurityAlertTemplateTests
{
    private const string EventKey = "platform.security_alert.v1";
    private static readonly FluidParser Parser = new();

    [Fact]
    public void Declares_its_variables_and_is_a_system_email()
    {
        var seed = Seed();
        var declared = seed.Variables.ToDictionary(v => v.Name);

        Assert.Equal(VariableType.String, declared["kind"].Type);
        Assert.Equal(VariableType.Number, declared["count"].Type);
        Assert.Equal(VariableType.Number, declared["window_minutes"].Type);
        Assert.Equal(VariableType.Date, declared["detected_at"].Type);
        Assert.Equal(VariableType.Url, declared["console_url"].Type);
        Assert.False(declared["ip_address"].Required);
        Assert.Equal("system-base", seed.LayoutKey);
        Assert.Equal(TemplateChannel.Email, seed.Channel);
    }

    // El dominio rechaza un asunto de más de 500 caracteres y la plantilla no se siembra.
    [Fact]
    public void Every_seed_subject_fits_the_limit() =>
        Assert.DoesNotContain(NotificationTemplateSeedSource.All, seed => seed.Subject.Length > 500);

    [Fact]
    public void Says_what_happened_how_often_and_links_to_the_alerts()
    {
        var (subject, html) = Render("En", "failed_logins_by_ip");

        Assert.Contains("failed sign-ins", subject);
        Assert.Contains("Repeated failed sign-ins from one IP", html);
        Assert.Contains("12 times in the last 15 minutes", html);
        Assert.Contains("203.0.113.x", html);
        Assert.Contains("href=\"https://console.example/security/alerts\"", html);
    }

    [Fact]
    public void Fact_alert_asks_to_check_the_change()
    {
        var (subject, html) = Render("En", "owner_changed", windowMinutes: 0);

        Assert.Contains("role or owner change", subject);
        Assert.Contains("Owner changed", html);
        Assert.Contains("Check that this change was expected", html);
    }

    [Fact]
    public void Speaks_spanish_to_a_spanish_reader()
    {
        var (subject, html) = Render("Es", "access_denied_by_user");

        Assert.Contains("Alerta de seguridad: accesos denegados", subject);
        Assert.Contains("12 veces en los últimos 15 minutos", html);
        Assert.Contains("Abrir la consola", html);
    }

    private static (string Subject, string Html) Render(string language, string kind, int windowMinutes = 15)
    {
        var seed = Seed();
        var context = new TemplateContext();
        context.SetValue("kind", kind);
        context.SetValue("count", 12);
        context.SetValue("window_minutes", windowMinutes);
        context.SetValue("office_id", "office-123");
        context.SetValue("ip_address", "203.0.113.x");
        context.SetValue("detected_at", "Dec 11, 2026");
        context.SetValue("console_url", "https://console.example/security/alerts");
        context.SetValue("product_name", "TaxOffix");
        context.SetValue("language", language);
        return (
            Parser.Parse(seed.Subject).Render(context, NullEncoder.Default),
            Parser.Parse(seed.Html).Render(context, NullEncoder.Default)
        );
    }

    private static NotificationTemplateSeed Seed() =>
        Assert.Single(NotificationTemplateSeedSource.All, item => item.EventKey == EventKey);
}
