using TaxVision.Auth.Application.Terms.Legal;

namespace TaxVision.Auth.Tests.Application;

/// <summary>Markdown restringido → HTML canónico y seguro (D-10, SEC-R3).</summary>
public sealed class LegalMarkdownTests
{
    [Fact]
    public void Headings_get_an_anchor_for_the_index()
    {
        var html = LegalMarkdown.ToHtml("# Terms of Service\n\n## 1. Your account");

        Assert.Contains("<h1 id=\"terms-of-service\">Terms of Service</h1>", html);
        Assert.Contains("<h2 id=\"1-your-account\">1. Your account</h2>", html);
    }

    [Fact]
    public void Paragraphs_emphasis_and_links()
    {
        var html = LegalMarkdown.ToHtml("You **must** read *this* and [our policy](https://taxoffix.com/privacy).");

        Assert.Contains("<p>You <strong>must</strong> read <em>this</em> and ", html);
        Assert.Contains("href=\"https://taxoffix.com/privacy\"", html);
        Assert.Contains(">our policy</a>", html);
    }

    [Fact]
    public void Lists_and_tables()
    {
        var html = LegalMarkdown.ToHtml(
            "- One\n- Two\n\n1. First\n2. Second\n\n| Data | Kept |\n|---|---|\n| Logs | 6 years |"
        );

        Assert.Contains("<ul><li>One</li><li>Two</li></ul>", html);
        Assert.Contains("<ol><li>First</li><li>Second</li></ol>", html);
        Assert.Contains("<th>Data</th>", html);
        Assert.Contains("<td>6 years</td>", html);
    }

    [Theory]
    [InlineData("<script>alert(1)</script>")]
    [InlineData("<img src=x onerror=alert(1)>")]
    [InlineData("[click](javascript:alert(1))")]
    public void Raw_html_and_unsafe_links_never_survive(string markdown)
    {
        var html = LegalMarkdown.ToHtml(markdown);

        Assert.DoesNotContain("<script", html, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("<img", html, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("javascript:", html, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void Uploaded_html_is_sanitized()
    {
        var html = LegalMarkdown.SanitizeHtml(
            "<h1 onclick=\"x()\">Terms</h1><script>alert(1)</script><p style=\"color:red\">Text</p>"
        );

        Assert.Contains("<h1>Terms</h1>", html);
        Assert.DoesNotContain("script", html);
        Assert.DoesNotContain("onclick", html);
    }

    [Fact]
    public void Same_markdown_gives_the_same_html()
    {
        Assert.Equal(LegalMarkdown.ToHtml("# A\n\nText"), LegalMarkdown.ToHtml("# A\r\n\r\nText"));
    }

    [Fact]
    public void Index_links_jump_to_a_section_of_the_same_document()
    {
        var html = LegalMarkdown.ToHtml("1. [Your account](#1-your-account)\n\n## 1. Your account");

        Assert.Contains("<a href=\"#1-your-account\">Your account</a>", html);
        Assert.Contains("<h2 id=\"1-your-account\">1. Your account</h2>", html);
    }

    [Theory]
    [InlineData("[x](#Bad_Id)")]
    [InlineData("[x](#a\"onclick=\"y)")]
    [InlineData("[x](#)")]
    public void Section_links_that_are_not_a_heading_anchor_stay_as_text(string markdown)
    {
        var html = LegalMarkdown.ToHtml(markdown);

        Assert.DoesNotContain("href", html);
        Assert.DoesNotContain("onclick", html);
    }
}
