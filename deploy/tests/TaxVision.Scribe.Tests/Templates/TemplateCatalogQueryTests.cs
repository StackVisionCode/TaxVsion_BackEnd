using TaxVision.Scribe.Application.Templates.Catalog;
using TaxVision.Scribe.Application.Templates.Seed;
using TaxVision.Scribe.Domain.Templates;
using TaxVision.Scribe.Tests.Rendering;

namespace TaxVision.Scribe.Tests.Templates;

/// <summary>
/// «Email templates» del CRM: catálogo de solo lectura de las plantillas de correo con disparador. Sin HTML fuente y
/// con datos de ejemplo fijos para la vista previa (nunca un enlace real).
/// </summary>
public sealed class TemplateCatalogQueryTests
{
    [Fact]
    public async Task Lists_only_email_templates_with_a_trigger()
    {
        var items = await GetTemplateCatalogHandler.Handle(
            new GetTemplateCatalogQuery(),
            new FakeEmailTemplateRepository(
                EmailTemplate
                    .CreateNew(
                        TaxVision.Scribe.Domain.TemplateScope.System,
                        null,
                        TaxVision.Scribe.Domain.ValueObjects.TemplateKey.Create("billing.invoice_sent").Value,
                        "Invoice",
                        null,
                        Guid.NewGuid(),
                        DateTime.UtcNow
                    )
                    .Value
            ),
            CancellationToken.None
        );

        Assert.NotEmpty(items);
        Assert.DoesNotContain(items, i => i.TemplateKey.Contains(".push.", StringComparison.Ordinal));
        Assert.DoesNotContain(items, i => i.TemplateKey is "sig.certificate.v1" or "subscription.payment_failed");
        Assert.Contains(items, i => i.TemplateKey == "billing.invoice_sent" && i.SenderPolicy == "OfficePreferred");
        Assert.All(items, i => Assert.False(string.IsNullOrWhiteSpace(i.Category)));
        Assert.All(items, i => Assert.False(i.Overridable));
    }

    [Fact]
    public async Task The_office_never_sees_platform_only_templates()
    {
        var items = await GetTemplateCatalogHandler.Handle(
            new GetTemplateCatalogQuery(),
            new FakeEmailTemplateRepository(
                EmailTemplate
                    .CreateNew(
                        TaxVision.Scribe.Domain.TemplateScope.System,
                        null,
                        TaxVision.Scribe.Domain.ValueObjects.TemplateKey.Create("auth.password_reset").Value,
                        "Password reset",
                        null,
                        Guid.NewGuid(),
                        DateTime.UtcNow
                    )
                    .Value
            ),
            CancellationToken.None
        );

        Assert.NotEmpty(items);
        Assert.DoesNotContain(items, i => i.SenderPolicy == nameof(SenderPolicy.SystemOnly));
    }

    [Fact]
    public async Task Preview_of_a_platform_only_template_is_not_found()
    {
        var systemOnly = NotificationTemplateSeedSource.All.First(s =>
            s.Channel == TemplateChannel.Email && s.SenderPolicy == SenderPolicy.SystemOnly
        );

        var result = await PreviewCatalogTemplateHandler.Handle(
            new PreviewCatalogTemplateQuery(Guid.NewGuid(), systemOnly.TemplateKey, "en"),
            null!,
            CancellationToken.None
        );

        Assert.True(result.IsFailure);
        Assert.Equal("EmailTemplate.NotFound", result.Error.Code);
    }

    [Fact]
    public void Never_returns_template_source()
    {
        var properties = typeof(TemplateCatalogItem).GetProperties().Select(p => p.Name).ToList();

        Assert.DoesNotContain(properties, p => p.Contains("Html", StringComparison.OrdinalIgnoreCase));
        Assert.DoesNotContain(properties, p => p.Contains("Source", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public void Catalog_preview_never_carries_a_real_link()
    {
        foreach (var seed in NotificationTemplateSeedSource.All.Where(s => s.Channel == TemplateChannel.Email))
        {
            var sample = SampleVariables.For(seed, "En");
            foreach (var variable in seed.Variables.Where(v => v.Type == VariableType.Url))
            {
                var value = sample[variable.Name]?.ToString();
                Assert.True(
                    value is null || value.StartsWith(SampleVariables.SampleLinkBase, StringComparison.Ordinal),
                    $"{seed.TemplateKey}.{variable.Name} = {value}"
                );
            }
        }
    }

    [Fact]
    public void Sample_dates_travel_typed_like_real_ones()
    {
        // Como en el cable real ({"$date": ...}): así la vista previa pinta «Apr 15, 2026» y no la fecha en crudo.
        foreach (var seed in NotificationTemplateSeedSource.All.Where(s => s.Channel == TemplateChannel.Email))
        {
            var sample = SampleVariables.For(seed, "En");
            foreach (var variable in seed.Variables.Where(v => v.Type == VariableType.Date))
            {
                var marker = Assert.IsAssignableFrom<IDictionary<string, object?>>(sample[variable.Name]);
                Assert.Equal("2026-04-15", Assert.Single(marker, m => m.Key == "$date").Value);
            }
        }
    }
}
