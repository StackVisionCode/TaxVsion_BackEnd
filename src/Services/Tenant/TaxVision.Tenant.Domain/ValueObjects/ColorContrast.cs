using System.Globalization;

namespace TaxVision.Tenant.Domain.ValueObjects;

/// <summary>Contraste WCAG 2.x entre dos colores <c>#RRGGBB</c>; el CRM hace el mismo cálculo al elegir.</summary>
public static class ColorContrast
{
    public const double Minimum = 4.5;

    public static double Ratio(string foreground, string background)
    {
        var a = RelativeLuminance(foreground);
        var b = RelativeLuminance(background);
        var (light, dark) = a >= b ? (a, b) : (b, a);
        return (light + 0.05) / (dark + 0.05);
    }

    public static bool MeetsMinimum(string foreground, string background) => Ratio(foreground, background) >= Minimum;

    private static double RelativeLuminance(string hex)
    {
        var value = hex.TrimStart('#');
        return 0.2126 * Channel(value, 0) + 0.7152 * Channel(value, 2) + 0.0722 * Channel(value, 4);
    }

    private static double Channel(string hex, int offset)
    {
        var c = int.Parse(hex.AsSpan(offset, 2), NumberStyles.HexNumber, CultureInfo.InvariantCulture) / 255.0;
        return c <= 0.03928 ? c / 12.92 : Math.Pow((c + 0.055) / 1.055, 2.4);
    }
}
