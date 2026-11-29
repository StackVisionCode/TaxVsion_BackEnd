using TaxVision.Signature.Infrastructure.Sealing.Footer;

namespace TaxVision.Signature.Tests.Sealing;

/// <summary>Texto exacto del pie compacto.</summary>
public sealed class FooterTextTests
{
    private const string Hash = "5727c450e597494e6edc571e32814a9ec4f191bc52a259d4600d35c3538e2a4c";
    private const string Completed = "Completed 2026-11-27 18:37 UTC";

    [Fact]
    public void Label_is_Original_SHA_256()
    {
        Assert.Equal("Original SHA-256", FooterText.Label);
        Assert.Equal(
            "TaxOffix • Completed 2026-11-27 18:37 UTC • Original SHA-256 5727 c450 e597…",
            Plain(FooterText.Variants("TaxOffix", Completed, Hash)[0])
        );
        Assert.DoesNotContain(
            "Doc SHA-256",
            string.Join("|", FooterText.Variants("TaxOffix", Completed, Hash).Select(Plain))
        );
    }

    [Fact]
    public void Fragment_is_the_first_12_hex_in_groups_of_4_followed_by_an_ellipsis()
    {
        Assert.Equal("5727 c450 e597…", FooterText.Fragment(Hash));
        Assert.Equal("5727 c450 e597…", FooterText.Fragment(Hash.ToUpperInvariant()));
        var variants = FooterText.Variants("TaxOffix", Completed, Hash);
        Assert.Equal(
            ["Completed 2026-11-27 18:37 UTC • Original SHA-256 5727 c450 e597…", "Original SHA-256 5727 c450 e597…"],
            variants.Skip(1).Select(Plain)
        );
        Assert.Equal("Page 3 / 12", FooterText.PageLabel(3, 12));
    }

    [Fact]
    public void Missing_hash_omits_the_hash_part()
    {
        Assert.Null(FooterText.Fragment(null));
        Assert.Null(FooterText.Fragment("not-a-hash"));
        var variants = FooterText.Variants("TaxOffix", Completed, null);

        Assert.Equal(
            ["TaxOffix • Completed 2026-11-27 18:37 UTC", "Completed 2026-11-27 18:37 UTC"],
            variants.Select(Plain)
        );
    }

    private static string Plain(IReadOnlyList<FooterSpan> spans) => string.Concat(spans.Select(span => span.Text));
}
