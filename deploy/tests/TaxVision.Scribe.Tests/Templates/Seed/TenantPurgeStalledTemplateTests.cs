using Fluid;
using TaxVision.Scribe.Application.Templates.Seed;
using TaxVision.Scribe.Domain.Templates;

namespace TaxVision.Scribe.Tests.Templates.Seed;

/// <summary>
/// CP-11: correo a los operadores cuando la purga de una oficina se estanca. Dice qué oficina, qué servicios faltan y
/// enlaza la oficina en la consola. En inglés y en español.
/// </summary>
public sealed class TenantPurgeStalledTemplateTests
{
    private const string EventKey = "platform.tenant_purge_stalled.v1";
    private static readonly FluidParser Parser = new();

    [Fact]
    public void Declares_its_variables_and_is_a_system_email()
    {
        var seed = Seed();
        var declared = seed.Variables.ToDictionary(v => v.Name);

        Assert.Equal(VariableType.String, declared["office_id"].Type);
        Assert.Equal(VariableType.String, declared["pending_services"].Type);
        Assert.Equal(VariableType.Number, declared["attempts"].Type);
        Assert.Equal(VariableType.Date, declared["stalled_at"].Type);
        Assert.Equal(VariableType.Url, declared["console_url"].Type);
        Assert.Equal("system-base", seed.LayoutKey);
        Assert.Equal(TemplateChannel.Email, seed.Channel);
    }

    [Fact]
    public void Says_which_office_and_services_and_links_to_it()
    {
        var (subject, html) = Render("En");

        Assert.Contains("purge", subject);
        Assert.Contains("Customer, Documents", html);
        Assert.Contains("office-123", html);
        Assert.Contains("href=\"https://console.example/offices/office-123\"", html);
    }

    [Fact]
    public void Speaks_spanish_to_a_spanish_reader()
    {
        var (subject, html) = Render("Es");

        Assert.Contains("purga", subject);
        Assert.Contains("Servicios pendientes", html);
    }

    private static (string Subject, string Html) Render(string language)
    {
        var seed = Seed();
        var context = new TemplateContext();
        context.SetValue("office_id", "office-123");
        context.SetValue("pending_services", "Customer, Documents");
        context.SetValue("attempts", 3);
        context.SetValue("stalled_at", "Dec 11, 2026");
        context.SetValue("console_url", "https://console.example/offices/office-123");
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
