using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using Org.BouncyCastle.Asn1;
using Org.BouncyCastle.Cms;

namespace TaxVision.Signature.Tests.Sealing;

/// <summary>
/// Lee la última firma de un PDF sellado como lo haría un verificador: el <c>/ByteRange</c>, el hueco de
/// <c>/Contents</c>, el CMS que contiene y los bytes firmados.
/// </summary>
public sealed partial class SignedPdfInspector
{
    public SignedPdfInspector(byte[] pdf)
    {
        Pdf = pdf;
        var text = Encoding.Latin1.GetString(pdf);
        var match = ByteRangePattern().Matches(text)[^1];
        Range = [.. Enumerable.Range(1, 4).Select(i => int.Parse(match.Groups[i].Value, CultureInfo.InvariantCulture))];
        Gap = text.Substring(Range[1], Range[2] - Range[1]);

        var hex = Gap.Trim('<', '>');
        RawCms = Convert.FromHexString(hex);
        using var asn = new Asn1InputStream(RawCms);
        Cms = asn.ReadObject().GetEncoded();

        SignedBytes = new byte[Range[1] + Range[3]];
        Buffer.BlockCopy(pdf, Range[0], SignedBytes, 0, Range[1]);
        Buffer.BlockCopy(pdf, Range[2], SignedBytes, Range[1], Range[3]);

        var dictionaryStart = text.LastIndexOf("/Type /Sig", StringComparison.Ordinal);
        SignatureDictionary = text[dictionaryStart..Range[1]];
    }

    public byte[] Pdf { get; }

    /// <summary>Los cuatro enteros del <c>/ByteRange</c>.</summary>
    public int[] Range { get; }

    /// <summary>Lo que queda fuera de la firma, tal cual.</summary>
    public string Gap { get; }

    /// <summary>Bytes del hueco decodificados (CMS más el relleno de ceros).</summary>
    public byte[] RawCms { get; }

    /// <summary>El CMS sin relleno.</summary>
    public byte[] Cms { get; }

    /// <summary>Los bytes que cubre el <c>/ByteRange</c>.</summary>
    public byte[] SignedBytes { get; }

    /// <summary>El diccionario de firma hasta el inicio del hueco.</summary>
    public string SignatureDictionary { get; }

    public SignerInformation Signer()
    {
        var signedData = new CmsSignedData(Cms);
        return signedData.GetSignerInfos().GetSigners().Single();
    }

    /// <summary>Verificación «detached» de BouncyCastle sobre los bytes dados.</summary>
    public bool VerifiesOver(byte[] content, byte[] certificateDer)
    {
        try
        {
            var certificate = new Org.BouncyCastle.X509.X509CertificateParser().ReadCertificate(certificateDer);
            var signedData = new CmsSignedData(new CmsProcessableByteArray(content), Cms);
            return signedData.GetSignerInfos().GetSigners().All(signer => signer.Verify(certificate));
        }
        catch (CmsException)
        {
            return false;
        }
    }

    [GeneratedRegex(@"/ByteRange \[(\d+) +(\d+) +(\d+) +(\d+) *\]")]
    private static partial Regex ByteRangePattern();
}
