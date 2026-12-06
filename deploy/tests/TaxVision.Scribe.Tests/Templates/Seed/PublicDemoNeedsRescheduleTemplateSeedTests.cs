using System.Text.RegularExpressions;
using Fluid;
using TaxVision.Scribe.Application.Templates.Seed;
using TaxVision.Scribe.Domain.Templates;

namespace TaxVision.Scribe.Tests.Templates.Seed;

/// <summary>
/// V2-F7-L03: el aviso «elige otra hora» de la demo pública. Declara todo lo que usa, sale en el idioma del visitante,
/// lleva el enlace de gestión y el plazo, y no ofrece la reunión (esa hora ya no va).
/// </summary>
public sealed class PublicDemoNeedsRescheduleTemplateSeedTests
{
    private const string Key = "demo.needs_reschedule.v1";
    private static readonly FluidParser Parser = new();

    [Fact]
    public void Declares_every_variable_it_uses_and_carries_its_version()
    {
        var seed = Seed();

        var declared = seed.Variables.Select(v => v.Name).ToHashSet();
        var used = Regex
            .Matches(seed.Html + seed.Subject, @"(?:\{\{\s*|\{%\s*(?:if|unless|elsif)\s+)([a-z_][a-z0-9_]*)")
            .Select(m => m.Groups[1].Value)
            .ToHashSet();
        Assert.Empty(used.Except(declared));
        Assert.Equal(Key, seed.TemplateKey);
        Assert.Equal(52, seed.ContentVersion);
        Assert.Equal("system-base", seed.LayoutKey);
        Assert.Equal(SenderPolicy.SystemOnly, NotificationTemplateSeedSource.DeclaredSenderPolicy(Key));
        Assert.Contains(NotificationTemplateSeedSource.VariablesWithPreheader(seed), v => v.Name == "preheader");
        Assert.DoesNotContain("TaxVision", seed.Html + seed.Subject);
        Assert.DoesNotContain("meeting_url", seed.Html);
    }

    [Theory]
    [InlineData(
        "En",
        "Pick a new time for your TaxOffix demo",
        "Pick a new time",
        "Saturday, November 21, 2026 at 10:00 AM"
    )]
    [InlineData(
        "Es",
        "Elige otro horario para tu demo de TaxOffix",
        "Elegir otro horario",
        "sábado 21 de noviembre de 2026 a las 10:00"
    )]
    public void Speaks_the_visitor_language_with_the_link_and_the_deadline(
        string language,
        string subject,
        string button,
        string deadline
    )
    {
        var (renderedSubject, html) = Render(
            new Dictionary<string, object?>
            {
                ["language"] = language,
                ["product_name"] = "TaxOffix",
                ["first_name"] = "Ana",
                ["date_local"] = "Thursday, November 19, 2026",
                ["time_local"] = "2:00 PM",
                ["time_zone_label"] = "New York time",
                ["manage_url"] = "https://taxoffix.io/demo/manage#token=abc",
                ["reschedule_by_local"] = deadline,
            }
        );

        Assert.Equal(subject, renderedSubject);
        Assert.Contains(button, html);
        Assert.Contains("https://taxoffix.io/demo/manage#token=abc", html);
        Assert.Contains(deadline, html);
    }

    private static (string Subject, string Html) Render(Dictionary<string, object?> vars)
    {
        var seed = Seed();
        var context = new TemplateContext();
        foreach (var (key, value) in vars)
            context.SetValue(key, value ?? string.Empty);
        return (Parser.Parse(seed.Subject).Render(context), Parser.Parse(seed.Html).Render(context));
    }

    private static NotificationTemplateSeed Seed() =>
        Assert.Single(NotificationTemplateSeedSource.All, item => item.EventKey == Key);
}
