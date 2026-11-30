using PdfSharp.Drawing;
using PdfSharp.Pdf;
using TaxVision.Signature.Application.Abstractions.Sealing;
using TaxVision.Signature.Domain.Requests;
using TaxVision.Signature.Infrastructure.Sealing.Geometry;

namespace TaxVision.Signature.Infrastructure.Sealing.Footer;

/// <summary>
/// Dibuja el pie compacto en cada página, sobre la página visible, salvo donde la franja ya tiene contenido o no
/// cabe ninguna variante. Nunca mueve, reduce ni tapa el contenido original (sin fondo). Con <c>None</c> no
/// analiza ni dibuja nada.
/// </summary>
public static class PageFooterRenderer
{
    public static FooterOutcome Apply(PdfDocument pdf, FooterMode mode, string brand, string completed, string? hashPre)
    {
        ArgumentNullException.ThrowIfNull(pdf);
        if (mode == FooterMode.None)
            return new FooterOutcome(FooterMode.None, 0);

        var variants = FooterText.Variants(brand, completed, hashPre);
        var skipped = 0;
        for (var i = 0; i < pdf.PageCount; i++)
            if (!TryDraw(pdf.Pages[i], FooterText.PageLabel(i + 1, pdf.PageCount), variants))
                skipped++;
        return new FooterOutcome(FooterMode.Compact, skipped, pdf.PageCount);
    }

    private static bool TryDraw(PdfPage page, string pageLabel, IReadOnlyList<IReadOnlyList<FooterSpan>> variants)
    {
        var visible = VisiblePage.From(page);
        if (FooterBandAnalyzer.IsOccupied(page, visible))
            return false;

        var fonts = new Fonts();
        using var measure = XGraphics.CreateMeasureContext(
            new XSize(visible.Width, visible.Height),
            XGraphicsUnit.Point,
            XPageDirection.Downwards
        );
        var widths = variants.Select(spans =>
            spans.Sum(span => measure.MeasureString(span.Text, fonts.For(span)).Width)
        );
        var labelWidth = measure.MeasureString(pageLabel, fonts.Text).Width;
        var chosen = FooterLayout.ChooseVariant(widths.ToList(), labelWidth, visible.Width);
        if (chosen < 0)
            return false;

        using var gfx = visible.OpenGraphics(page);
        var baseline = visible.Height - FooterLayout.Baseline;
        var x = FooterLayout.SideMargin;
        foreach (var span in variants[chosen])
        {
            var font = fonts.For(span);
            gfx.DrawString(span.Text, font, Brush(span), new XPoint(x, baseline));
            x += gfx.MeasureString(span.Text, font).Width;
        }
        var labelX = visible.Width - FooterLayout.SideMargin - labelWidth;
        gfx.DrawString(pageLabel, fonts.Text, new XSolidBrush(FooterLayout.TextColor), new XPoint(labelX, baseline));
        return true;
    }

    private static XSolidBrush Brush(FooterSpan span) =>
        new(span.Style == FooterSpanStyle.Brand ? FooterLayout.BrandColor : FooterLayout.TextColor);

    private sealed class Fonts
    {
        public XFont Brand { get; } = FooterLayout.BrandFont();

        public XFont Text { get; } = FooterLayout.TextFont();

        public XFont Mono { get; } = FooterLayout.MonoFont();

        public XFont For(FooterSpan span) =>
            span.Style switch
            {
                FooterSpanStyle.Brand => Brand,
                FooterSpanStyle.Mono => Mono,
                _ => Text,
            };
    }
}
