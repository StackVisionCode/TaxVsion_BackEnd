using System.Net;
using System.Text.RegularExpressions;

namespace TaxVision.Campaigns.Domain.Campaigns;

/// <summary>
/// F3-06 (CA-16): lo que una campaña nunca lleva, porque sale por la cuenta de correo compartida de TaxOffix:
/// scripts, marcos, formularios, atributos de evento (<c>on*</c>), enlaces <c>javascript:</c> y redirecciones por
/// <c>meta refresh</c>. Se rechaza en vez de limpiar en silencio, para no cambiar el diseño del correo.
/// </summary>
public static partial class CampaignHtmlPolicy
{
    private static readonly string[] ScriptSchemes = ["javascript:", "vbscript:", "data:text/html"];

    public static bool IsUnsafe(string content)
    {
        if (DangerousTag().IsMatch(content))
            return true;

        foreach (Match tag in Tag().Matches(content))
        {
            // Sin los valores entre comillas: un ">" o un "on" dentro de un alt no engaña.
            var bare = QuotedValue().Replace(tag.Value, "\"\"");
            if (EventAttribute().IsMatch(bare) || MetaRefresh().IsMatch(tag.Value))
                return true;

            foreach (Match attribute in UrlAttribute().Matches(tag.Value))
                if (RunsScript(attribute.Groups["value"].Value))
                    return true;
        }

        return false;
    }

    // Como el navegador: decodifica entidades y quita espacios y caracteres de control antes del esquema.
    private static bool RunsScript(string rawValue)
    {
        var decoded = WebUtility.HtmlDecode(rawValue);
        var compact = new string(decoded.Where(c => c > ' ').ToArray()).ToLowerInvariant();
        // values="a;b" de una animación SVG lleva varias URLs.
        return compact
            .Split(';')
            .Any(part => ScriptSchemes.Any(scheme => part.StartsWith(scheme, StringComparison.Ordinal)));
    }

    [GeneratedRegex(
        @"<\s*/?\s*(script|iframe|frame|frameset|object|embed|applet|form|base)\b",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant
    )]
    private static partial Regex DangerousTag();

    // Una etiqueta completa, respetando los ">" dentro de valores entre comillas.
    [GeneratedRegex(
        @"<[a-z][^\s/>""']*(?:""[^""]*""|'[^']*'|[^'"">])*(?:>|$)",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant
    )]
    private static partial Regex Tag();

    [GeneratedRegex(@"""[^""]*""|'[^']*'", RegexOptions.CultureInvariant)]
    private static partial Regex QuotedValue();

    // Atributo on* (onerror=, onclick=, ...); "data-onboarding" no cuenta.
    [GeneratedRegex(@"[\s/""']on[a-z]+\s*=", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex EventAttribute();

    [GeneratedRegex(
        @"[\s/""'](?:href|src|action|formaction|background|xlink:href|values|to|from)\s*=\s*(?:""(?<value>[^""]*)""|'(?<value>[^']*)'|(?<value>[^\s>]+))",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant
    )]
    private static partial Regex UrlAttribute();

    [GeneratedRegex(
        @"<\s*meta\b[^>]*http-equiv\s*=\s*[""']?\s*refresh",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant
    )]
    private static partial Regex MetaRefresh();
}
