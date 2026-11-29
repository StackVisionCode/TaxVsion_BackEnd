using PdfSharp.Drawing;
using TaxVision.Signature.Infrastructure.Sealing.Geometry;

namespace TaxVision.Signature.Infrastructure.Sealing.Footer;

/// <summary>
/// Geometría del pie compacto, en puntos y desde la esquina inferior izquierda de la página visible: una línea
/// con la base a 20 pt, márgenes de 36 pt, sin regla ni fondo. La franja que mira la salvaguarda va de 16 a 29 pt.
/// </summary>
public static class FooterLayout
{
    public const double Baseline = 20;
    public const double SideMargin = 36;
    public const double Gap = 12;
    public const double FontSize = 6.5;
    public const double BandBottom = 16;
    public const double BandTop = 29;
    public const double BandSideGuard = 34;

    public static readonly XColor BrandColor = XColor.FromArgb(20, 45, 90);
    public static readonly XColor TextColor = XColor.FromArgb(55, 65, 81);

    public static XFont BrandFont() => new("Helvetica", FontSize, XFontStyleEx.Bold);

    public static XFont TextFont() => new("Helvetica", FontSize, XFontStyleEx.Regular);

    public static XFont MonoFont() => new("Courier", FontSize, XFontStyleEx.Regular);

    /// <summary>Franja del pie en coordenadas visibles.</summary>
    public static PdfBox Band(double visibleWidth) =>
        new(BandSideGuard, BandBottom, visibleWidth - BandSideGuard, BandTop);

    /// <summary>Punto más bajo de la tinta del pie: la base menos el descendente más hondo de sus fuentes.</summary>
    public static double InkBottom()
    {
        var deepest = new[] { BrandFont(), TextFont(), MonoFont() }.Max(Descent);
        return Baseline - deepest;
    }

    /// <summary>
    /// Primera variante del texto de la izquierda que cabe con los márgenes, la separación y el número de página;
    /// -1 si ninguna cabe (la página queda sin pie).
    /// </summary>
    public static int ChooseVariant(IReadOnlyList<double> leftWidths, double pageLabelWidth, double visibleWidth)
    {
        for (var i = 0; i < leftWidths.Count; i++)
            if (SideMargin + leftWidths[i] + Gap + pageLabelWidth + SideMargin <= visibleWidth)
                return i;
        return -1;
    }

    private static double Descent(XFont font) =>
        font.Size * font.Metrics.Descent / Math.Max(1, (double)font.Metrics.UnitsPerEm);
}
