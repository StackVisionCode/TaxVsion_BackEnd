using System.Text.RegularExpressions;
using TaxVision.Scribe.Domain.Projections;

namespace TaxVision.Scribe.Infrastructure.Rendering;

/// <summary>
/// SCR-PB: traduce la marca de correo a variables de <c>tenant-base</c>. Defensa en profundidad (INV-9): un color que
/// no es <c>#RRGGBB</c> o un estilo fuera de la lista no llega al layout (queda el de la plataforma); los textos los
/// escapa Fluid. Pisa lo que el caller haya mandado con esos nombres.
/// </summary>
internal static partial class OfficeBrandVariables
{
    private static readonly HashSet<string> HeaderStyles = new(StringComparer.Ordinal)
    {
        "LogoAndName",
        "LogoOnly",
        "NameOnly",
    };

    private static readonly string[] Owned =
    [
        "brand_primary_color",
        "brand_accent_color",
        "brand_header_style",
        "brand_signature_line",
        "brand_footer_note_lines",
        "brand_hide_address",
        "tenant_phone",
        "tenant_contact_email",
        "tenant_website",
        "tenant_booking_url",
    ];

    public static IReadOnlyDictionary<string, object?> Apply(
        IReadOnlyDictionary<string, object?> variables,
        TenantEmailBrandValues brand,
        TenantProfileRef? profile
    )
    {
        var result = new Dictionary<string, object?>(variables, StringComparer.OrdinalIgnoreCase);
        foreach (var name in Owned)
            result.Remove(name);

        SetIfPresent(result, "brand_primary_color", ValidColor(brand.PrimaryColor));
        SetIfPresent(result, "brand_accent_color", ValidColor(brand.AccentColor));
        SetIfPresent(result, "brand_header_style", HeaderStyles.Contains(brand.HeaderStyle) ? brand.HeaderStyle : null);
        SetIfPresent(result, "brand_signature_line", brand.SignatureLine);
        if (!string.IsNullOrWhiteSpace(brand.FooterNote))
            result["brand_footer_note_lines"] = brand.FooterNote.ReplaceLineEndings("\n").Split('\n');
        if (!brand.ShowAddress)
            result["brand_hide_address"] = true;
        SetIfPresent(result, "tenant_phone", brand.ShowPhone ? profile?.Phone : null);
        SetIfPresent(result, "tenant_contact_email", brand.ShowEmail ? profile?.ContactEmail : null);
        SetIfPresent(result, "tenant_website", brand.ShowWebsite ? profile?.Website : null);
        SetIfPresent(result, "tenant_booking_url", brand.ShowBookingLink ? profile?.BookingUrl : null);
        return result;
    }

    /// <summary>Azul de los botones y enlaces de las plantillas sembradas.</summary>
    private const string TemplateButtonColor = "#1E466B";

    /// <summary>
    /// Con color principal elegido, los botones y enlaces del cuerpo llevan el de la oficina. El color ya viene
    /// validado (<c>#RRGGBB</c>, contraste 4.5:1); sin color, el cuerpo queda igual.
    /// </summary>
    public static string PaintBody(string bodyHtml, IReadOnlyDictionary<string, object?> variables) =>
        variables.TryGetValue("brand_primary_color", out var value) && value is string color
            ? bodyHtml.Replace(TemplateButtonColor, color, StringComparison.OrdinalIgnoreCase)
            : bodyHtml;

    private static void SetIfPresent(Dictionary<string, object?> variables, string name, string? value)
    {
        if (!string.IsNullOrWhiteSpace(value))
            variables[name] = value;
    }

    private static string? ValidColor(string? value) =>
        value is not null && HexColor().IsMatch(value) ? value.ToUpperInvariant() : null;

    [GeneratedRegex("^#[0-9A-Fa-f]{6}$", RegexOptions.CultureInvariant)]
    private static partial Regex HexColor();
}
