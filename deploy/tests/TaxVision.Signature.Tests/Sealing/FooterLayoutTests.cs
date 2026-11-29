using PdfSharp.Fonts;
using TaxVision.Signature.Infrastructure.Sealing;
using TaxVision.Signature.Infrastructure.Sealing.Footer;
using TaxVision.Signature.Infrastructure.Sealing.Geometry;

namespace TaxVision.Signature.Tests.Sealing;

/// <summary>Geometría del pie compacto: franja, tinta y variante por ancho.</summary>
public sealed class FooterLayoutTests
{
    public FooterLayoutTests()
    {
        if (GlobalFontSettings.FontResolver is null)
            GlobalFontSettings.FontResolver = new SealingFontResolver();
    }

    [Fact]
    public void Band_is_16_to_29pt_with_34pt_side_guards()
    {
        Assert.Equal(new PdfBox(34, 16, 578, 29), FooterLayout.Band(612));
        Assert.Equal(20, FooterLayout.Baseline);
        Assert.Equal(36, FooterLayout.SideMargin);
    }

    [Fact]
    public void Ink_stays_above_18pt()
    {
        Assert.True(FooterLayout.InkBottom() >= 18, $"ink starts at {FooterLayout.InkBottom():0.00} pt");
    }

    [Fact]
    public void Narrow_page_falls_back_to_a_shorter_variant()
    {
        double[] widths = [248, 217, 111];

        Assert.Equal(0, FooterLayout.ChooseVariant(widths, 40, 612));
        // 36 + 248 + 12 + 40 + 36 = 372 > 360; 36 + 217 + 12 + 40 + 36 = 341 ≤ 360.
        Assert.Equal(1, FooterLayout.ChooseVariant(widths, 40, 360));
        Assert.Equal(2, FooterLayout.ChooseVariant(widths, 40, 300));
    }

    [Fact]
    public void Page_too_narrow_gets_no_footer()
    {
        Assert.Equal(-1, FooterLayout.ChooseVariant([248, 217, 111], 40, 200));
    }
}
