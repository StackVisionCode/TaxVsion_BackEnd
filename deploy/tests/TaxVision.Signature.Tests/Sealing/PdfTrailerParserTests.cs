using System.Text;
using TaxVision.Signature.Infrastructure.Sealing.Pades;

namespace TaxVision.Signature.Tests.Sealing;

/// <summary>
/// El catálogo que redefine la firma conserva sus claves y suelta el <c>/AcroForm</c> anterior, sea una referencia o
/// un diccionario en línea (con anidación), sin dejar restos que rompan el diccionario.
/// </summary>
public sealed class PdfTrailerParserTests
{
    [Fact]
    public void Inline_acroform_is_stripped_without_breaking_the_catalog()
    {
        var pdf = MinimalPdf(
            "/Type /Catalog /Pages 2 0 R /AcroForm << /Fields [3 0 R] /DR << /Font << >> >> /XFA 5 0 R >> /Lang (en)"
        );

        var trailer = PdfTrailerParser.Parse(pdf).Value;

        Assert.DoesNotContain("AcroForm", trailer.RootCatalogKeys);
        Assert.DoesNotContain("XFA", trailer.RootCatalogKeys);
        Assert.DoesNotContain("<<", trailer.RootCatalogKeys);
        Assert.Contains("/Pages 2 0 R", trailer.RootCatalogKeys);
        Assert.Contains("/Lang (en)", trailer.RootCatalogKeys);
    }

    [Fact]
    public void Referenced_acroform_is_stripped_and_the_rest_is_kept()
    {
        var pdf = MinimalPdf("/Type /Catalog /AcroForm 7 0 R /Pages 2 0 R");

        var trailer = PdfTrailerParser.Parse(pdf).Value;

        Assert.Equal("/Type /Catalog  /Pages 2 0 R", trailer.RootCatalogKeys);
    }

    [Fact]
    public void Full_catalog_dictionary_keeps_the_acroform_for_the_long_term_update()
    {
        var pdf = MinimalPdf("/Type /Catalog /Pages 2 0 R /AcroForm 7 0 R");

        var trailer = PdfTrailerParser.Parse(pdf).Value;

        Assert.Contains("/AcroForm 7 0 R", trailer.RootCatalogDictionary);
    }

    [Fact]
    public void Removing_a_key_does_not_touch_a_longer_key_with_the_same_start() =>
        Assert.Equal("/DSSX 4 0 R ", PdfTrailerParser.WithoutKey("/DSSX 4 0 R /DSS << /Certs [1 0 R] >>", "/DSS"));

    private static byte[] MinimalPdf(string catalog)
    {
        var body = $"%PDF-1.7\n1 0 obj\n<< {catalog} >>\nendobj\n";
        var xref = body.Length;
        var text =
            body
            + $"xref\n0 2\n0000000000 65535 f \n0000000009 00000 n \ntrailer\n<< /Size 8 /Root 1 0 R >>\nstartxref\n{xref}\n%%EOF\n";
        return Encoding.Latin1.GetBytes(text);
    }
}
