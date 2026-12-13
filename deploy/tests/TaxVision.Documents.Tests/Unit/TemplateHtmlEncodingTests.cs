using Microsoft.Extensions.Logging.Abstractions;
using TaxVision.Documents.Application.Generations.ClientFormSummary;
using TaxVision.Documents.Infrastructure.Rendering;
using Xunit;

namespace TaxVision.Documents.Tests.Unit;

/// <summary>SP-08: lo que escribe un cliente del portal llega a la plantilla como texto, nunca como HTML.</summary>
public sealed class TemplateHtmlEncodingTests
{
    private const string Injected = "<img src=x onerror=alert(1)><script>alert(2)</script>";

    private static IReadOnlyDictionary<string, object?> SampleData(string title, string customerName) =>
        new Dictionary<string, object?>
        {
            ["summary"] = new Dictionary<string, object>
            {
                ["title"] = title,
                ["customerName"] = customerName,
                ["versionNumber"] = 1,
                ["revisionNumber"] = 1,
                ["submittedAt"] = "2026-10-28 23:07 UTC",
                ["completedAt"] = "2026-10-28 23:09 UTC",
                ["generatedOn"] = "2026-10-28 23:09 UTC",
                ["pages"] = new List<object>(),
                ["attachments"] = new List<object>(),
                ["hasAttachments"] = false,
                ["logo"] = "",
                ["brandColor"] = "#0074d4",
                ["displayName"] = "Office Name",
                ["showSignatureBox"] = false,
            },
        };

    private static async Task<string> RenderAsync(string title, string customerName)
    {
        var renderer = new TemplateDocumentRenderer(NullLogger<TemplateDocumentRenderer>.Instance);
        var result = await renderer.RenderHtmlAsync(
            ClientFormSubmissionSummaryRequestedConsumer.TemplateKey,
            1,
            Guid.Empty,
            SampleData(title, customerName)
        );
        Assert.True(result.IsSuccess);
        return result.Value;
    }

    [Fact]
    public async Task Client_supplied_values_are_html_encoded()
    {
        var html = await RenderAsync(Injected, Injected);

        Assert.DoesNotContain("<script>alert(2)", html);
        Assert.DoesNotContain("<img src=x", html);
        Assert.Contains("&lt;script&gt;", html);
    }

    [Fact]
    public async Task Accented_text_stays_readable()
    {
        var html = await RenderAsync("Declaración 2026", "José Núñez");

        Assert.Contains("Declaración 2026", html);
        Assert.Contains("José Núñez", html);
    }
}
