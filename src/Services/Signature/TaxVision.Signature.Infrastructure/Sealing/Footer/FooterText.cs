using System.Globalization;
using TaxVision.Signature.Domain.Requests.ValueObjects;

namespace TaxVision.Signature.Infrastructure.Sealing.Footer;

/// <summary>
/// Texto exacto del pie compacto: <c>{marca} • Completed … UTC • Original SHA-256 5727 c450 e597…</c> y, a la
/// derecha, <c>Page i / n</c>. Las variantes van de la más larga a la más corta.
/// </summary>
public static class FooterText
{
    public const string Label = "Original SHA-256";
    private const string Separator = " • ";
    private const char Ellipsis = '…';

    /// <summary>Los primeros 12 hex del original en tres grupos de 4 y «…»; null si no hay hash válido.</summary>
    public static string? Fragment(string? hashPre)
    {
        var hash = DocumentHash.Create(hashPre);
        if (hash.IsFailure)
            return null;
        var reference = hash.Value.ShortReference();
        return $"{reference[..4]} {reference[4..8]} {reference[8..12]}{Ellipsis}";
    }

    public static IReadOnlyList<IReadOnlyList<FooterSpan>> Variants(string brand, string completed, string? hashPre)
    {
        var fragment = Fragment(hashPre);
        if (fragment is null)
            return
            [
                [new(brand, FooterSpanStyle.Brand), new($"{Separator}{completed}", FooterSpanStyle.Text)],
                [new(completed, FooterSpanStyle.Text)],
            ];

        return
        [
            [
                new(brand, FooterSpanStyle.Brand),
                new($"{Separator}{completed}{Separator}{Label} ", FooterSpanStyle.Text),
                new(fragment, FooterSpanStyle.Mono),
            ],
            [new($"{completed}{Separator}{Label} ", FooterSpanStyle.Text), new(fragment, FooterSpanStyle.Mono)],
            [new($"{Label} ", FooterSpanStyle.Text), new(fragment, FooterSpanStyle.Mono)],
        ];
    }

    public static string PageLabel(int page, int pageCount) =>
        string.Create(CultureInfo.InvariantCulture, $"Page {page} / {pageCount}");
}
