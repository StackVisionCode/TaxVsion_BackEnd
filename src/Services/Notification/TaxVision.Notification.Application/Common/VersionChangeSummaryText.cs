using System.Text.RegularExpressions;

namespace TaxVision.Notification.Application.Common;

/// <summary>
/// PRC-06: el resumen del cambio de condiciones del plan («price $50.00 → $60.00 per month; included users 10 → 3»)
/// llega de Subscription en inglés, con frases fijas. Para quien lee en español se traduce pieza por pieza; una pieza
/// desconocida queda tal cual. En inglés sale igual que llega.
/// </summary>
public static partial class VersionChangeSummaryText
{
    public static string For(string? summary, string? language)
    {
        if (string.IsNullOrWhiteSpace(summary) || !IsSpanish(language))
            return summary ?? string.Empty;

        return string.Join("; ", summary.Split("; ").Select(part => Translate(part.Trim(), language!)));
    }

    private static string Translate(string part, string language)
    {
        if (part == "no changes to your price or limits")
            return EmailText.For("version_change.none", language);
        if (Price().Match(part) is { Success: true } price)
            return EmailText.For(
                "version_change.price",
                language,
                new Dictionary<string, string>
                {
                    ["from"] = price.Groups["from"].Value,
                    ["to"] = price.Groups["to"].Value,
                    ["cycle"] = EmailText.For($"version_change.cycle.{price.Groups["cycle"].Value}", language),
                }
            );
        if (Change().Match(part) is { Success: true } change)
            return EmailText.For(
                $"version_change.{ChangeKey(change.Groups["what"].Value)}",
                language,
                new Dictionary<string, string>
                {
                    ["from"] = change.Groups["from"].Value,
                    ["to"] = change.Groups["to"].Value,
                }
            );
        if (Modules().Match(part) is { Success: true } modules)
            return EmailText.For(
                $"version_change.{modules.Groups["verb"].Value}",
                language,
                new Dictionary<string, string> { ["items"] = modules.Groups["items"].Value }
            );
        return part;
    }

    private static string ChangeKey(string what) =>
        what switch
        {
            "included users" => "users",
            "storage" => "storage",
            _ => "invitations",
        };

    private static bool IsSpanish(string? language) =>
        language?.Trim().StartsWith("es", StringComparison.OrdinalIgnoreCase) == true;

    [GeneratedRegex(@"^price (?<from>.+) → (?<to>.+) per (?<cycle>month|quarter|year)$")]
    private static partial Regex Price();

    [GeneratedRegex(@"^(?<what>included users|storage|pending invitations) (?<from>.+) → (?<to>.+)$")]
    private static partial Regex Change();

    [GeneratedRegex(@"^(?<verb>adds|removes) (?<items>.+)$")]
    private static partial Regex Modules();
}
