using System.Text.RegularExpressions;
using Fluid;
using TaxVision.Scribe.Application.Templates.Seed;
using TaxVision.Scribe.Domain.Templates;

namespace TaxVision.Scribe.Tests.Templates.Seed;

/// <summary>
/// PRC-06: aviso de cambio de precio de un add-on o de un tipo de asiento. Lo manda la plataforma con su marca, sin
/// enlaces de acceso a la cuenta, y ninguna oficina puede sustituirlo. Dice qué cambia, el precio actual y el nuevo,
/// desde cuándo, y que lo ya pagado no cambia, en inglés y en español.
/// </summary>
public sealed class PriceChangeScheduledTemplateTests
{
    private static readonly FluidParser Parser = new();

    [Fact]
    public void Is_a_branded_system_template_without_account_links_that_offices_cannot_replace()
    {
        var seed = Seed();

        Assert.Equal("subscription.price_change_scheduled.v1", seed.EventKey);
        Assert.Equal("system-base", seed.LayoutKey);
        Assert.False(seed.Overridable);
        Assert.False(
            NotificationTemplateSeedSource
                .CreateKeyPolicy()
                .CanTenantOverride(TaxVision.Scribe.Domain.ValueObjects.TemplateKey.Create(seed.TemplateKey).Value)
        );
        Assert.DoesNotContain(seed.Variables, v => v.Type == VariableType.Url);
        Assert.DoesNotContain("href=", seed.Html, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void Declares_every_variable_it_uses()
    {
        var seed = Seed();
        var declared = seed.Variables.Select(v => v.Name).ToHashSet();
        var used = Regex
            .Matches(seed.Html + seed.Subject, @"(?:\{\{\s*|\{%\s*(?:if|unless)\s+)([a-z_][a-z0-9_]*)")
            .Select(m => m.Groups[1].Value)
            .ToHashSet();

        Assert.Empty(used.Except(declared));
    }

    [Theory]
    [InlineData(null, "Storage +10 GB", "$29.00", "$34.00", "What you've already paid doesn't change")]
    [InlineData("Es", "Storage +10 GB", "$29.00", "$34.00", "Lo que ya pagaste no cambia")]
    public void Says_what_changes_the_current_and_new_price_and_that_paid_periods_stay(
        string? language,
        string concept,
        string current,
        string updated,
        string paidNote
    )
    {
        var (subject, html) = Render(language);

        Assert.Contains(concept, subject, StringComparison.Ordinal);
        Assert.Contains(concept, html, StringComparison.Ordinal);
        Assert.Contains(current, html, StringComparison.Ordinal);
        Assert.Contains(updated, html, StringComparison.Ordinal);
        Assert.Contains("Monthly", html, StringComparison.Ordinal);
        Assert.Contains(paidNote, html, StringComparison.Ordinal);
    }

    private static (string Subject, string Html) Render(string? language)
    {
        var context = new TemplateContext();
        foreach (
            var (name, value) in new (string, object)[]
            {
                ("concept_name", "Storage +10 GB"),
                ("quantity", "1"),
                ("billing_cycle", "Monthly"),
                ("current_amount", "$29.00"),
                ("new_amount", "$34.00"),
                ("effective_date", "December 29, 2026"),
                ("product_name", "TaxOffix"),
                ("language", language ?? string.Empty),
            }
        )
            context.SetValue(name, value);
        var seed = Seed();
        return (
            Parser.Parse(seed.Subject).Render(context, NullEncoder.Default),
            Parser.Parse(seed.Html).Render(context, NullEncoder.Default)
        );
    }

    private static NotificationTemplateSeed Seed() =>
        Assert.Single(
            NotificationTemplateSeedSource.All,
            item => item.TemplateKey == "subscription.price_change_scheduled"
        );
}
