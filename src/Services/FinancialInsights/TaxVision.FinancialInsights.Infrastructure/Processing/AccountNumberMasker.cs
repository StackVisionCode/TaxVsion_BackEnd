using System.Text.RegularExpressions;

namespace TaxVision.FinancialInsights.Infrastructure.Processing;

/// <summary>
/// Tapa los números de cuenta del texto antes de enviarlo al modelo y deja los últimos 4. Solo actúa sobre un
/// número largo pegado a un rótulo de cuenta; ese mismo número se tapa después en todo el documento. Montos,
/// fechas, cheques y referencias quedan idénticos. Las páginas que viajan como imagen no se pueden tapar.
/// </summary>
public static partial class AccountNumberMasker
{
    public const string Hidden = "····";
    private const int MinDigits = 8;
    private const int Kept = 4;

    // Rótulo y, a continuación, dígitos seguidos o en grupos separados por un espacio o un guion.
    [GeneratedRegex(
        @"\b(?:accounts?|acct|routing|cuenta)\b[^\d\n]{0,30}(?<!-)(?<number>\d{8,20}|\d{2,6}(?:[ -]\d{2,6}){1,5})(?![.,/]?\d)",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant
    )]
    private static partial Regex Labelled();

    [GeneratedRegex(
        @"\bIBAN\b[^\w\n]{0,5}(?<number>[A-Z]{2}\d{2}(?: ?[A-Z0-9]{4}){2,7}(?: ?[A-Z0-9]{1,3})?)(?![A-Z0-9])",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant
    )]
    private static partial Regex Iban();

    // Lo que parece una fecha no es un número de cuenta.
    [GeneratedRegex(@"(?:19|20)\d{2}-\d{1,2}-\d{1,2}|\d{1,2}-\d{1,2}-(?:19|20)\d{2}")]
    private static partial Regex DateLike();

    public static IReadOnlyList<ExtractedPage> Mask(IReadOnlyList<ExtractedPage> pages)
    {
        var numbers = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var page in pages)
        {
            foreach (Match match in Labelled().Matches(page.Text))
            {
                var number = match.Groups["number"].Value;
                var digits = string.Concat(number.Where(char.IsAsciiDigit));
                if (digits.Length >= MinDigits && !DateLike().IsMatch(number))
                    numbers.Add(digits);
            }
            foreach (Match match in Iban().Matches(page.Text))
                numbers.Add(string.Concat(match.Groups["number"].Value.Where(char.IsAsciiLetterOrDigit)));
        }
        if (numbers.Count == 0)
            return pages;

        // El más largo primero: uno corto nunca deja a medias a otro que lo contiene.
        var patterns = numbers
            .OrderByDescending(n => n.Length)
            .Select(n =>
                (
                    Pattern: new Regex(
                        "(?<![A-Za-z0-9])"
                            + string.Join("[ -]?", n.Select(c => Regex.Escape(c.ToString())))
                            + "(?![A-Za-z0-9])",
                        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant
                    ),
                    Masked: Hidden + n[^Kept..]
                )
            )
            .ToArray();
        return pages
            .Select(page =>
                page with
                {
                    Text = patterns.Aggregate(page.Text, (text, p) => p.Pattern.Replace(text, p.Masked)),
                }
            )
            .ToArray();
    }
}
