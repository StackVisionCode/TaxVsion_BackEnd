using BuildingBlocks.Infrastructure.Email;

namespace TaxVision.Postmaster.Tests.Mime;

// CA-11: los enlaces con token no pasan por el rastreo de clics de SMTP2GO.
public sealed class TokenLinkTrackingTests
{
    [Theory]
    [InlineData("https://acme.taxoffix.com/signature/public/Xk3fP9qL2mN8vR4tY7wZ1a")]
    [InlineData("https://acme.taxoffix.com/pay/Xk3fP9qL2mN8vR4tY7wZ1a")]
    [InlineData("https://acme.taxoffix.com/unsubscribe?token=abc")]
    [InlineData("https://acme.taxoffix.com/campaigns/public/unsubscribe/abc")]
    [InlineData("https://acme.taxoffix.com/reset-password?token=abc")]
    [InlineData("https://acme.taxoffix.com/portal/client/auth/reset-password/new?token=abc")]
    [InlineData("https://acme.taxoffix.com/accept-invitation?token=abc")]
    [InlineData("https://acme.taxoffix.com/confirm-email?token=abc")]
    [InlineData("https://acme.taxoffix.com/f/Xk3fP9qL2mN8vR4tY7wZ1a")]
    [InlineData("https://acme.taxoffix.com/d/Xk3fP9qL2mN8vR4tY7wZ1a")]
    [InlineData("https://acme.taxoffix.com/s/Xk3fP9qL2mN8vR4tY7wZ1a?email=a%40b.com")]
    [InlineData("https://acme.taxoffix.com/storage/public/Xk3fP9qL2mN8vR4tY7wZ1a?email=a%40b.com")]
    [InlineData("https://acme.taxoffix.com/portal/client/forms/3f2b8c1e-7d4a-4f6b-9a1c-2e5d8f7b6a90")]
    [InlineData("https://app.taxoffix.com/register?plan=pro&cycle=monthly&r=abc")]
    [InlineData("https://acme.taxoffix.com/n/open?ev=abc")]
    [InlineData("https://acme.taxoffix.com/client/auth/activate?code=abc")]
    [InlineData("https://acme.taxoffix.com/x?resetToken=abc")]
    [InlineData("HTTPS://ACME.TAXOFFIX.COM/UNSUBSCRIBE?TOKEN=ABC")]
    public void IsTokenLink_is_true_for_links_with_a_token(string url) =>
        Assert.True(TokenLinkTracking.IsTokenLink(url));

    [Theory]
    [InlineData("https://www.irs.gov/refunds")]
    [InlineData("https://acme.taxoffix.com/")]
    [InlineData("https://acme.taxoffix.com/portal/client/documents")]
    [InlineData("https://acme.taxoffix.com/blog/tax-season-checklist?utm_source=email")]
    [InlineData("mailto:office@acme.com")]
    [InlineData("tel:+15555550100")]
    [InlineData("#top")]
    [InlineData("")]
    [InlineData(null)]
    public void IsTokenLink_is_false_for_plain_links(string? url) => Assert.False(TokenLinkTracking.IsTokenLink(url));

    [Fact]
    public void MarkTokenLinks_marks_only_the_token_links()
    {
        const string html =
            "<p><a href=\"https://acme.taxoffix.com/unsubscribe?token=abc&amp;x=1\" style=\"color:#000;\">Unsubscribe</a>"
            + " <a href='https://acme.taxoffix.com/pay/Xk3fP9qL2mN8vR4tY7wZ1a'>Pay</a>"
            + " <A HREF=https://acme.taxoffix.com/signature/public/Xk3fP9qL2mN8vR4tY7wZ1a>Sign</A>"
            + " <a href=\"https://www.irs.gov/refunds\">IRS</a></p>";

        var result = TokenLinkTracking.MarkTokenLinks(html);

        Assert.Contains(
            "<a href=\"https://acme.taxoffix.com/unsubscribe?token=abc&amp;x=1\" style=\"color:#000;\" data-no-track no-track>",
            result
        );
        Assert.Contains(
            "<a href='https://acme.taxoffix.com/pay/Xk3fP9qL2mN8vR4tY7wZ1a' data-no-track no-track>",
            result
        );
        Assert.Contains(
            "<A HREF=https://acme.taxoffix.com/signature/public/Xk3fP9qL2mN8vR4tY7wZ1a data-no-track no-track>",
            result
        );
        Assert.Contains("<a href=\"https://www.irs.gov/refunds\">IRS</a>", result);
    }

    [Fact]
    public void MarkTokenLinks_does_not_mark_twice()
    {
        const string html = "<a href=\"https://acme.taxoffix.com/pay/Xk3fP9qL2mN8vR4tY7wZ1a\" data-no-track>Pay</a>";

        Assert.Equal(html, TokenLinkTracking.MarkTokenLinks(html));
    }
}
