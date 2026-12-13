using Fluid;
using TaxVision.Scribe.Application.Templates.Seed;
using TaxVision.Scribe.Domain.Templates;

namespace TaxVision.Scribe.Tests.Templates.Seed;

/// <summary>
/// PB-14 (D-95): correo mensual a los administradores con los clientes archivados sin actividad. Dice cuántos, desde
/// cuándo y dónde está la lista; aclara que nada se borra solo. En inglés y en español.
/// </summary>
public sealed class ArchivedClientsReviewTemplateTests
{
    private const string EventKey = "customer.archived_clients_review_due.v1";
    private static readonly FluidParser Parser = new();

    [Fact]
    public void Declares_its_variables_and_is_a_system_email()
    {
        var seed = Seed();
        var declared = seed.Variables.ToDictionary(v => v.Name);

        Assert.Equal(VariableType.Number, declared["client_count"].Type);
        Assert.Equal(VariableType.Number, declared["inactive_years"].Type);
        Assert.Equal(VariableType.Url, declared["action_url"].Type);
        Assert.True(declared["action_url"].Required);
        Assert.Equal("system-base", seed.LayoutKey);
        Assert.Equal(TemplateChannel.Email, seed.Channel);
        Assert.Contains(NotificationTemplateSeedSource.VariablesWithPreheader(seed), v => v.Name == "preheader");
    }

    [Fact]
    public void Says_how_many_links_to_the_list_and_that_nothing_is_deleted()
    {
        var (subject, html) = Render(Seed(), "En");

        Assert.Contains("12", subject + html);
        Assert.Contains("7 years", html);
        Assert.Contains("href=\"https://office.example/clients/archived-review\"", html);
        Assert.Contains("Nothing is deleted automatically", html);
    }

    [Fact]
    public void Speaks_spanish_to_a_spanish_reader()
    {
        var (subject, html) = Render(Seed(), "Es");

        Assert.Contains("clientes archivados", subject);
        Assert.Contains("No se borra nada automáticamente", html);
    }

    private static (string Subject, string Html) Render(NotificationTemplateSeed seed, string language)
    {
        var context = new TemplateContext();
        context.SetValue("client_count", 12);
        context.SetValue("inactive_years", 7);
        context.SetValue("action_url", "https://office.example/clients/archived-review");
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
