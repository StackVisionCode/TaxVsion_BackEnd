using TaxVision.Documents.Infrastructure.Rendering;
using Xunit;

namespace TaxVision.Documents.Tests.Unit;

/// <summary>SP-08: el HTML que imprime Chromium lleva una CSP que solo admite recursos embebidos.</summary>
public sealed class PdfHtmlPolicyTests
{
    [Fact]
    public void Inserts_the_policy_inside_the_head()
    {
        var html = PdfHtmlPolicy.WithContentSecurityPolicy("<!DOCTYPE html><html><head><title>x</title></head></html>");

        Assert.StartsWith("<!DOCTYPE html><html><head><meta http-equiv=\"Content-Security-Policy\"", html);
        Assert.Contains("default-src 'none'", html);
    }

    [Fact]
    public void Prepends_the_policy_when_there_is_no_head()
    {
        var html = PdfHtmlPolicy.WithContentSecurityPolicy("<p>ok</p>");

        Assert.StartsWith("<meta http-equiv=\"Content-Security-Policy\"", html);
        Assert.EndsWith("<p>ok</p>", html);
    }
}
