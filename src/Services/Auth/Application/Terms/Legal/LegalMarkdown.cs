using System.Globalization;
using System.Net;
using System.Text;
using System.Text.RegularExpressions;
using Ganss.Xss;

namespace TaxVision.Auth.Application.Terms.Legal;

/// <summary>
/// Markdown restringido del Legal Center (D-10) → HTML canónico. Soporta títulos, párrafos, listas, tablas,
/// énfasis, enlaces http/https/mailto, enlaces a un título del mismo documento (#título) y separadores. El HTML del texto se escapa siempre y el resultado pasa por
/// una lista blanca: un documento legal nunca lleva scripts, estilos ni imágenes (SEC-R3).
/// </summary>
public static partial class LegalMarkdown
{
    private static readonly HtmlSanitizer Sanitizer = BuildSanitizer();

    public static string ToHtml(string markdown)
    {
        var lines = (markdown ?? string.Empty).Replace("\r\n", "\n").Replace('\r', '\n').Split('\n');
        var html = new StringBuilder();
        var paragraph = new List<string>();
        var slugs = new HashSet<string>(StringComparer.Ordinal);

        void FlushParagraph()
        {
            if (paragraph.Count == 0)
                return;
            html.Append("<p>").Append(Inline(string.Join(' ', paragraph))).Append("</p>\n");
            paragraph.Clear();
        }

        for (var i = 0; i < lines.Length; i++)
        {
            var line = lines[i].TrimEnd();
            var trimmed = line.Trim();

            if (trimmed.Length == 0)
            {
                FlushParagraph();
                continue;
            }

            var heading = HeadingRegex().Match(trimmed);
            if (heading.Success)
            {
                FlushParagraph();
                var level = heading.Groups[1].Value.Length;
                var text = heading.Groups[2].Value.Trim();
                var id = UniqueSlug(text, slugs);
                html.Append(CultureInfo.InvariantCulture, $"<h{level} id=\"{id}\">{Inline(text)}</h{level}>\n");
                continue;
            }

            if (RuleRegex().IsMatch(trimmed))
            {
                FlushParagraph();
                html.Append("<hr>\n");
                continue;
            }

            if (IsTableRow(trimmed) && i + 1 < lines.Length && TableSeparatorRegex().IsMatch(lines[i + 1].Trim()))
            {
                FlushParagraph();
                html.Append("<table><thead><tr>");
                foreach (var cell in Cells(trimmed))
                    html.Append("<th>").Append(Inline(cell)).Append("</th>");
                html.Append("</tr></thead><tbody>");
                i += 2;
                for (; i < lines.Length && IsTableRow(lines[i].Trim()); i++)
                {
                    html.Append("<tr>");
                    foreach (var cell in Cells(lines[i].Trim()))
                        html.Append("<td>").Append(Inline(cell)).Append("</td>");
                    html.Append("</tr>");
                }
                i--;
                html.Append("</tbody></table>\n");
                continue;
            }

            var bullet = BulletRegex().Match(trimmed);
            var numbered = NumberedRegex().Match(trimmed);
            if (bullet.Success || numbered.Success)
            {
                FlushParagraph();
                var ordered = numbered.Success;
                var tag = ordered ? "ol" : "ul";
                html.Append('<').Append(tag).Append('>');
                for (; i < lines.Length; i++)
                {
                    var item = lines[i].Trim();
                    var match = ordered ? NumberedRegex().Match(item) : BulletRegex().Match(item);
                    if (!match.Success)
                        break;
                    html.Append("<li>").Append(Inline(match.Groups[1].Value.Trim())).Append("</li>");
                }
                i--;
                html.Append("</").Append(tag).Append(">\n");
                continue;
            }

            paragraph.Add(trimmed);
        }

        FlushParagraph();
        return Sanitizer.Sanitize(html.ToString());
    }

    /// <summary>HTML subido por un operador: misma lista blanca que el Markdown convertido.</summary>
    public static string SanitizeHtml(string html) => Sanitizer.Sanitize(html ?? string.Empty);

    /// <summary>Documento completo y autónomo: el HTML saneado dentro de una página con estilo de lectura propio.</summary>
    public static string Document(string sanitizedBody) =>
        "<!DOCTYPE html>\n<html><head><meta charset=\"utf-8\">"
        + "<meta name=\"viewport\" content=\"width=device-width, initial-scale=1\">"
        + "<style>body{font-family:system-ui,sans-serif;line-height:1.6;max-width:72ch;margin:2rem auto;padding:0 1rem;color:#1f2937}"
        + "table{border-collapse:collapse}th,td{border:1px solid #d1d5db;padding:.4rem .6rem;text-align:left}</style>"
        + "</head><body>\n"
        + sanitizedBody
        + "\n</body></html>\n";

    private static string Inline(string text)
    {
        // Primero se escapa todo; después se reconstruyen solo enlaces y énfasis.
        var encoded = WebUtility.HtmlEncode(text);
        encoded = LinkRegex()
            .Replace(
                encoded,
                match =>
                {
                    var url = WebUtility.HtmlDecode(match.Groups[2].Value).Trim();
                    var label = match.Groups[1].Value;
                    // Enlace del índice a un título del mismo documento.
                    if (SectionLinkRegex().IsMatch(url))
                        return $"<a href=\"{url}\">{label}</a>";
                    return IsSafeUrl(url)
                        ? $"<a href=\"{WebUtility.HtmlEncode(url)}\" rel=\"noopener noreferrer\">{label}</a>"
                        : label;
                }
            );
        encoded = BoldRegex().Replace(encoded, "<strong>$1</strong>");
        encoded = ItalicRegex().Replace(encoded, "<em>$1</em>");
        return encoded;
    }

    private static bool IsSafeUrl(string url) =>
        url.StartsWith("https://", StringComparison.OrdinalIgnoreCase)
        || url.StartsWith("http://", StringComparison.OrdinalIgnoreCase)
        || url.StartsWith("mailto:", StringComparison.OrdinalIgnoreCase);

    private static bool IsTableRow(string line) => line.StartsWith('|') && line.EndsWith('|') && line.Length > 1;

    private static IEnumerable<string> Cells(string row) => row.Trim('|').Split('|').Select(cell => cell.Trim());

    private static string UniqueSlug(string text, HashSet<string> used)
    {
        var slug = SlugRegex().Replace(text.ToLowerInvariant(), "-").Trim('-');
        if (slug.Length == 0)
            slug = "section";
        var unique = slug;
        for (var n = 2; !used.Add(unique); n++)
            unique = $"{slug}-{n}";
        return unique;
    }

    private static HtmlSanitizer BuildSanitizer()
    {
        var sanitizer = new HtmlSanitizer();
        sanitizer.AllowedTags.Clear();
        foreach (
            var tag in new[]
            {
                "h1",
                "h2",
                "h3",
                "h4",
                "h5",
                "h6",
                "p",
                "ul",
                "ol",
                "li",
                "strong",
                "em",
                "b",
                "i",
                "a",
                "table",
                "thead",
                "tbody",
                "tr",
                "th",
                "td",
                "hr",
                "br",
                "div",
                "span",
                "section",
                "blockquote",
                "code",
                "pre",
            }
        )
            sanitizer.AllowedTags.Add(tag);
        sanitizer.AllowedAttributes.Clear();
        sanitizer.AllowedAttributes.Add("href");
        sanitizer.AllowedAttributes.Add("id");
        sanitizer.AllowedAttributes.Add("rel");
        sanitizer.AllowedSchemes.Clear();
        sanitizer.AllowedSchemes.Add("http");
        sanitizer.AllowedSchemes.Add("https");
        sanitizer.AllowedSchemes.Add("mailto");
        sanitizer.AllowedCssProperties.Clear();
        sanitizer.AllowedAtRules.Clear();
        sanitizer.KeepChildNodes = true;
        return sanitizer;
    }

    [GeneratedRegex(@"^(#{1,6})\s+(.+)$")]
    private static partial Regex HeadingRegex();

    [GeneratedRegex(@"^(-{3,}|\*{3,})$")]
    private static partial Regex RuleRegex();

    [GeneratedRegex(@"^\|?\s*:?-{3,}:?\s*(\|\s*:?-{3,}:?\s*)*\|?$")]
    private static partial Regex TableSeparatorRegex();

    [GeneratedRegex(@"^[-*+]\s+(.+)$")]
    private static partial Regex BulletRegex();

    [GeneratedRegex(@"^\d{1,3}[.)]\s+(.+)$")]
    private static partial Regex NumberedRegex();

    [GeneratedRegex(@"\[([^\]]+)\]\(([^)\s]+)\)")]
    private static partial Regex LinkRegex();

    // Mismo alfabeto que UniqueSlug: minúsculas, dígitos y guiones.
    [GeneratedRegex(@"^#[a-z0-9][a-z0-9-]*$")]
    private static partial Regex SectionLinkRegex();

    [GeneratedRegex(@"\*\*(.+?)\*\*")]
    private static partial Regex BoldRegex();

    [GeneratedRegex(@"(?<![*\w])\*(?!\s)(.+?)(?<!\s)\*(?![*\w])")]
    private static partial Regex ItalicRegex();

    [GeneratedRegex(@"[^a-z0-9]+")]
    private static partial Regex SlugRegex();
}
