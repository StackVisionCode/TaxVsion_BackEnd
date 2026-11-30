using System.Security.Cryptography;
using BuildingBlocks.Platform;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Org.BouncyCastle.Asn1;
using Org.BouncyCastle.Asn1.Cms;
using Org.BouncyCastle.Asn1.Pkcs;
using PdfSharp.Fonts;
using PdfSharp.Pdf;
using TaxVision.Signature.Application.Abstractions.Sealing;
using TaxVision.Signature.Domain.Requests;
using TaxVision.Signature.Infrastructure.Sealing;
using TaxVision.Signature.Infrastructure.Sealing.Cms;
using TaxVision.Signature.Infrastructure.Sealing.Pades;

namespace TaxVision.Signature.Tests.Sealing;

/// <summary>
/// La firma incrustada valida con semántica PAdES: <c>messageDigest</c> = SHA-256 de los bytes del
/// <c>/ByteRange</c>, CMS en DER y atributos firmados de ETSI EN 319 142-1.
/// </summary>
public sealed class PadesBSealerTests : IDisposable
{
    private readonly ThrowawaySealer _seal = new();

    public PadesBSealerTests()
    {
        if (GlobalFontSettings.FontResolver is null)
            GlobalFontSettings.FontResolver = new SealingFontResolver();
    }

    public void Dispose() => _seal.Dispose();

    [Fact]
    public void Embedded_signature_verifies_over_the_byte_range_bytes()
    {
        var signed = Inspect();

        Assert.True(signed.VerifiesOver(signed.SignedBytes, _seal.CertificateDer));
    }

    [Fact]
    public void Message_digest_attribute_equals_sha256_of_the_byte_range()
    {
        var signed = Inspect();

        var digest = SignedAttribute(signed, CmsAttributes.MessageDigest);
        var value = Asn1OctetString.GetInstance(digest.AttrValues[0]).GetOctets();
        Assert.Equal(SHA256.HashData(signed.SignedBytes), value);
    }

    [Fact]
    public void Cms_is_der_encoded()
    {
        var signed = Inspect();

        // 30 80 = BER de longitud indefinida; DER exige longitud definida.
        Assert.NotEqual(0x80, signed.RawCms[1]);
        Assert.Equal(signed.Cms, Asn1Object.FromByteArray(signed.Cms).GetEncoded(Asn1Encodable.Der));
    }

    [Fact]
    public void Signed_attributes_have_signing_certificate_v2_and_no_signing_time()
    {
        var attributes = Inspect().Signer().SignedAttributes;

        Assert.NotNull(attributes[PkcsObjectIdentifiers.IdAASigningCertificateV2]);
        Assert.Null(attributes[CmsAttributes.SigningTime]);
    }

    [Fact]
    public void Content_type_attribute_is_id_data()
    {
        var contentType = SignedAttribute(Inspect(), CmsAttributes.ContentType);

        Assert.Equal(PkcsObjectIdentifiers.Data, DerObjectIdentifier.GetInstance(contentType.AttrValues[0]));
    }

    [Fact]
    public void Signature_dictionary_has_M_and_no_Cert()
    {
        var dictionary = Inspect().SignatureDictionary;

        Assert.Contains("/M (D:", dictionary);
        Assert.DoesNotContain("/Cert", dictionary);
        Assert.Contains("/SubFilter /ETSI.CAdES.detached", dictionary);
    }

    [Fact]
    public void Changing_one_byte_of_the_sealed_pdf_breaks_the_signature()
    {
        var signed = Inspect();
        Assert.True(signed.VerifiesOver(signed.SignedBytes, _seal.CertificateDer));

        var tampered = (byte[])signed.SignedBytes.Clone();
        tampered[tampered.Length / 3] ^= 0x01;

        Assert.False(signed.VerifiesOver(tampered, _seal.CertificateDer));
    }

    [Fact]
    public void Sealing_records_the_level_the_engine_really_reached()
    {
        var request = new SealingRequest(BlankPdf(), [], new string('a', 64), "footer", Style);

        var signed = new PdfSharpSealingEngine(new FixedPlatformSettings(), _seal.Sealer).Seal(request);
        var unsigned = new PdfSharpSealingEngine(new FixedPlatformSettings()).Seal(request);

        // Sin TSA configurado: firma válida sin sello de tiempo.
        Assert.Equal(SealLevel.BaselineB, signed.SealLevel);
        Assert.Equal(SealLevel.Degraded, unsigned.SealLevel);
    }

    [Fact]
    public void Timestamp_is_an_unsigned_attribute_and_the_cms_stays_der()
    {
        using var seal = new ThrowawaySealer(Tsa(TestTimestampAuthority.Behavior.Grant));

        var result = seal.Sealer.Sign(BlankPdf());

        var signed = new SignedPdfInspector(result.SignedPdfBytes);
        Assert.True(result.HasTimestamp);
        Assert.NotNull(signed.Signer().UnsignedAttributes?[PkcsObjectIdentifiers.IdAASignatureTimeStampToken]);
        Assert.Equal(signed.Cms, Asn1Object.FromByteArray(signed.Cms).GetEncoded(Asn1Encodable.Der));
        Assert.True(signed.VerifiesOver(signed.SignedBytes, seal.CertificateDer));
    }

    [Fact]
    public void Unavailable_timestamp_authority_is_a_transient_failure()
    {
        using var seal = new ThrowawaySealer(Tsa(TestTimestampAuthority.Behavior.HttpError));

        Assert.Throws<TimestampUnavailableException>(() => seal.Sealer.Sign(BlankPdf()));
    }

    [Fact]
    public void On_the_last_attempt_an_unavailable_timestamp_seals_at_B_B()
    {
        using var seal = new ThrowawaySealer(Tsa(TestTimestampAuthority.Behavior.Unreachable));
        var request = new SealingRequest(BlankPdf(), [], new string('a', 64), "footer", Style)
        {
            AllowSealWithoutTimestamp = true,
        };

        var result = new PdfSharpSealingEngine(new FixedPlatformSettings(), seal.Sealer).Seal(request);

        Assert.Equal(SealLevel.BaselineB, result.SealLevel);
        var signed = new SignedPdfInspector(result.SealedPdfBytes);
        Assert.True(signed.VerifiesOver(signed.SignedBytes, seal.CertificateDer));
    }

    [Fact]
    public void Granted_timestamp_is_recorded_as_B_T()
    {
        using var seal = new ThrowawaySealer(Tsa(TestTimestampAuthority.Behavior.Grant));
        var request = new SealingRequest(BlankPdf(), [], new string('a', 64), "footer", Style);

        Assert.Equal(
            SealLevel.BaselineT,
            new PdfSharpSealingEngine(new FixedPlatformSettings(), seal.Sealer).Seal(request).SealLevel
        );
    }

    [Fact]
    public void Footer_is_inside_the_signed_byte_range()
    {
        var request = new SealingRequest(BlankPdf(), [], new string('a', 64), "footer", Style);
        var sealedPdf = new PdfSharpSealingEngine(new FixedPlatformSettings(), _seal.Sealer).Seal(request);

        var signed = new SignedPdfInspector(sealedPdf.SealedPdfBytes);

        // El pie está en la revisión firmada: lo único fuera del ByteRange es la cadena /Contents.
        Assert.Contains("Original SHA-256", PdfText.Of(sealedPdf.SealedPdfBytes));
        Assert.StartsWith("<", signed.Gap);
        Assert.EndsWith(">", signed.Gap);
        Assert.Equal(new PadesOptions().ContentsReservedBytes * 2 + 2, signed.Gap.Length);
        Assert.True(signed.VerifiesOver(signed.SignedBytes, _seal.CertificateDer));
    }

    // ------------------------------------------------------------------

    private static FreeTsaClient Tsa(TestTimestampAuthority.Behavior behavior) =>
        new(
            new TestTimestampAuthority(behavior).Client(),
            Options.Create(new TsaClientOptions { Endpoint = "https://tsa.test/tsr" }),
            NullLogger<FreeTsaClient>.Instance
        );

    private static readonly StampStyle Style = new(true, "MM/dd/yyyy", AutoFontMinPt: 6, AutoFontMaxPt: 12);

    private SignedPdfInspector Inspect() => new(_seal.Sealer.Sign(BlankPdf()).SignedPdfBytes);

    private static Org.BouncyCastle.Asn1.Cms.Attribute SignedAttribute(
        SignedPdfInspector signed,
        DerObjectIdentifier oid
    ) => signed.Signer().SignedAttributes[oid] ?? throw new Xunit.Sdk.XunitException($"missing attribute {oid}");

    private sealed class FixedPlatformSettings : IPlatformSettings
    {
        public PlatformSettingsSnapshot Current { get; } =
            new(
                1,
                "TaxOffix",
                "TaxOffix LLC",
                "taxoffix.io",
                "api.taxoffix.io",
                "support@taxoffix.io",
                "billing@taxoffix.io"
            );
    }

    private static byte[] BlankPdf()
    {
        using var document = new PdfDocument();
        document.AddPage();
        using var stream = new MemoryStream();
        document.Save(stream, closeStream: false);
        return stream.ToArray();
    }
}
