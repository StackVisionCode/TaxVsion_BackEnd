using System.Security.Cryptography;
using BuildingBlocks.Platform;
using PdfSharp.Fonts;
using PdfSharp.Pdf.IO;
using TaxVision.Signature.Application.Abstractions.Sealing;
using TaxVision.Signature.Domain.Requests;
using TaxVision.Signature.Infrastructure.Sealing;
using TaxVision.Signature.Tests.Sealing;

namespace TaxVision.Signature.Tests;

public class PdfSharpCertificateRendererTests
{
    private static readonly IPlatformSettings Platform = new FixedPlatformSettings();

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

    public PdfSharpCertificateRendererTests()
    {
        // PdfSharp 6.x exige un IFontResolver explícito (lo registra el arranque del servicio).
        if (GlobalFontSettings.FontResolver is null)
            GlobalFontSettings.FontResolver = new SealingFontResolver();
    }

    private static CertificateSignerEntry Signer(int order, string? ua = null) =>
        new(
            SignerId: Guid.NewGuid(),
            FullName: $"Signer Number {order} With A Fairly Long Display Name",
            Email: $"signer.number.{order}.with.a.very.long.local.part@example-domain.com",
            Order: order,
            Status: SignerStatus.Signed,
            FirstViewedAtUtc: DateTime.UtcNow.AddMinutes(-30),
            ConsentAcceptedAtUtc: DateTime.UtcNow.AddMinutes(-20),
            SignedAtUtc: DateTime.UtcNow.AddMinutes(-order),
            ClientIp: "203.0.113.7",
            UserAgent: ua
        );

    private static CertificateOfCompletionModel Model(
        int signerCount,
        string? issuer = null,
        byte[]? tenantLogo = null
    ) =>
        new(
            SignatureRequestId: Guid.NewGuid(),
            Title: "Resumen operacional con un título deliberadamente largo para forzar el ajuste de línea por ancho medido",
            Category: "Fiscal",
            CreatedAtUtc: DateTime.UtcNow.AddHours(-2),
            CompletedAtUtc: DateTime.UtcNow,
            SignersGlobal: Enumerable
                .Range(1, signerCount)
                .Select(i =>
                    Signer(
                        i,
                        ua: "Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/151.0.0.0 Safari/537.36 VeryLongToken/abcdefghijklmnopqrstuvwxyz0123456789"
                    )
                )
                .ToList(),
            Documents:
            [
                new CertificateDocumentEntry(
                    Guid.NewGuid(),
                    1,
                    "Form 1040 - Individual Income Tax Return",
                    new string('a', 64),
                    new string('b', 64),
                    DateTime.UtcNow,
                    Enumerable
                        .Range(1, signerCount)
                        .Select(i => new CertificateDocumentSignerEntry(
                            Guid.NewGuid(),
                            $"Signer Number {i}",
                            DateTime.UtcNow.AddMinutes(-i),
                            "203.0.113.7",
                            "Mozilla/5.0"
                        ))
                        .ToList()
                ),
                new CertificateDocumentEntry(
                    Guid.NewGuid(),
                    2,
                    "Supporting W-2",
                    new string('c', 64),
                    new string('d', 64),
                    DateTime.UtcNow,
                    [
                        new CertificateDocumentSignerEntry(
                            Guid.NewGuid(),
                            "Signer Number 1",
                            DateTime.UtcNow.AddMinutes(-1),
                            "203.0.113.7",
                            "Mozilla/5.0"
                        ),
                    ]
                ),
            ],
            IssuerName: issuer,
            TenantLogo: tenantLogo
        );

    [Fact]
    public void Renders_a_nonempty_pdf_with_matching_checksum()
    {
        var renderer = new PdfSharpCertificateRenderer(Platform);

        var result = renderer.Render(Model(1));

        Assert.NotEmpty(result.CertificatePdfBytes);
        Assert.Equal(
            Convert.ToHexString(SHA256.HashData(result.CertificatePdfBytes)).ToLowerInvariant(),
            result.ChecksumSha256
        );
        // Cabecera de un PDF válido.
        Assert.StartsWith("%PDF", System.Text.Encoding.ASCII.GetString(result.CertificatePdfBytes, 0, 4));
    }

    [Fact]
    public void Paginates_many_signers_without_throwing()
    {
        var renderer = new PdfSharpCertificateRenderer(Platform);

        var result = renderer.Render(Model(12, issuer: "Manfer Tax Office"));

        Assert.NotEmpty(result.CertificatePdfBytes);
    }

    [Fact]
    public void Ignores_an_unreadable_logo_instead_of_failing()
    {
        var renderer = new PdfSharpCertificateRenderer(Platform);

        var result = renderer.Render(Model(1, tenantLogo: [1, 2, 3, 4]));

        Assert.NotEmpty(result.CertificatePdfBytes);
    }

    [Fact]
    public void Renders_the_seal_panel_and_signer_verification_without_throwing()
    {
        var renderer = new PdfSharpCertificateRenderer(Platform);

        var signer = new CertificateSignerEntry(
            SignerId: Guid.NewGuid(),
            FullName: "Minato F. Kenyimura",
            Email: "minato@example.com",
            Order: 1,
            Status: SignerStatus.Signed,
            FirstViewedAtUtc: DateTime.UtcNow.AddMinutes(-10),
            ConsentAcceptedAtUtc: DateTime.UtcNow.AddMinutes(-9),
            SignedAtUtc: DateTime.UtcNow.AddMinutes(-1),
            ClientIp: "198.51.100.24",
            UserAgent: "Mozilla/5.0",
            VerificationMethod: "Email OTP",
            CaptureMethod: "Typed signature"
        );

        var model = new CertificateOfCompletionModel(
            SignatureRequestId: Guid.NewGuid(),
            Title: "2024 Form 8879 e-file Authorization",
            Category: "Fiscal",
            CreatedAtUtc: DateTime.UtcNow.AddHours(-1),
            CompletedAtUtc: DateTime.UtcNow,
            SignersGlobal: [signer],
            Documents:
            [
                new CertificateDocumentEntry(
                    Guid.NewGuid(),
                    1,
                    "Form_8879_2024.pdf",
                    new string('a', 64),
                    new string('b', 64),
                    DateTime.UtcNow,
                    [
                        new CertificateDocumentSignerEntry(
                            signer.SignerId,
                            signer.FullName,
                            DateTime.UtcNow,
                            signer.ClientIp,
                            signer.UserAgent
                        ),
                    ]
                ),
            ],
            IssuerName: "Reyes Tax & Accounting, LLC",
            Seal: new CertificateSealInfo(
                "CN=TaxOffix Signature Service, O=TaxOffix, C=US",
                "CN=TaxOffix Signature Service, O=TaxOffix, C=US",
                "0098272DF02BB7964D",
                "sha256RSA (3072-bit)",
                DateTime.UtcNow.AddYears(5)
            )
        );

        var result = renderer.Render(model);

        Assert.NotEmpty(result.CertificatePdfBytes);
        Assert.StartsWith("%PDF", System.Text.Encoding.ASCII.GetString(result.CertificatePdfBytes, 0, 4));
    }

    // H3: la fila «Signature standard» del resumen sale completa, sin recortar.
    [Fact]
    public void The_signature_standard_is_printed_in_full()
    {
        var model = SealedModel();

        var text = PdfText.Of(new PdfSharpCertificateRenderer(Platform).Render(model).CertificatePdfBytes);

        var compact = string.Concat(text.Where(c => !char.IsWhiteSpace(c)));
        Assert.Contains("PAdESB-B·sha256RSA(3072-bit)", compact);
        Assert.DoesNotContain("sha256RSA (…", text);
    }

    // H4: sin logo de plataforma no hay imagen de respaldo; en su lugar va el nombre de marca.
    [Fact]
    public void Without_a_platform_logo_the_brand_name_takes_its_place()
    {
        var pdf = new PdfSharpCertificateRenderer(Platform).Render(Model(1)).CertificatePdfBytes;

        using var document = PdfReader.Open(new MemoryStream(pdf), PdfDocumentOpenMode.Import);
        Assert.Equal(0, Images(document.Pages[0]));
        Assert.Contains("TaxOffix", PdfText.OfPage(document.Pages[0]).Split(Environment.NewLine));
    }

    [Fact]
    public void With_a_platform_logo_that_logo_is_drawn()
    {
        var model = Model(1) with { PlatformLogo = Convert.FromBase64String(OnePixelPng) };

        var pdf = new PdfSharpCertificateRenderer(Platform).Render(model).CertificatePdfBytes;

        using var document = PdfReader.Open(new MemoryStream(pdf), PdfDocumentOpenMode.Import);
        Assert.Equal(1, Images(document.Pages[0]));
        Assert.DoesNotContain("TaxOffix", PdfText.OfPage(document.Pages[0]).Split(Environment.NewLine));
    }

    // H6: «Reference:» queda separado del párrafo legal, no pegado a su última línea.
    [Fact]
    public void The_reference_stands_apart_from_the_legal_paragraph()
    {
        var pdf = new PdfSharpCertificateRenderer(Platform).Render(Model(1)).CertificatePdfBytes;

        using var document = PdfReader.Open(new MemoryStream(pdf), PdfDocumentOpenMode.Import);
        var baselines = SmallTextBaselines(document.Pages[document.PageCount - 1]);
        // Los tres últimos: última línea del párrafo, «Reference:» y su valor (misma línea base).
        var lastParagraphLine = baselines[^3];
        var reference = baselines[^2];
        Assert.True(
            Math.Abs(lastParagraphLine - reference) >= 14,
            $"paragraph {lastParagraphLine:0.0}, reference {reference:0.0}"
        );
    }

    private const string OnePixelPng =
        "iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAYAAAAfFcSJAAAADUlEQVR42mNkYPhfDwAChwGA60e6kgAAAABJRU5ErkJggg==";

    private static CertificateOfCompletionModel SealedModel()
    {
        var model = Model(1);
        return model with
        {
            Documents = [model.Documents[0] with { SealLevel = SealLevel.BaselineB }],
            Seal = new CertificateSealInfo(
                "CN=TaxOffix Signature Service, O=TaxOffix, C=US",
                "CN=TaxOffix Signature Service, O=TaxOffix, C=US",
                "0098272DF02BB7964D",
                "sha256RSA (3072-bit)",
                DateTime.UtcNow.AddYears(5)
            ),
        };
    }

    private static int Images(PdfSharp.Pdf.PdfPage page)
    {
        var objects = page.Resources.Elements.GetDictionary("/XObject");
        if (objects is null)
            return 0;
        return objects
            .Elements.Values.Select(item =>
                item is PdfSharp.Pdf.Advanced.PdfReference reference
                    ? reference.Value as PdfSharp.Pdf.PdfDictionary
                    : item as PdfSharp.Pdf.PdfDictionary
            )
            .Count(dictionary => dictionary?.Elements.GetName("/Subtype") == "/Image");
    }

    // Líneas base (y) de los textos de 7.5 pt de la página, en orden de dibujo.
    private static List<double> SmallTextBaselines(PdfSharp.Pdf.PdfPage page)
    {
        var baselines = new List<double>();
        var y = 0.0;
        var size = 0.0;
        foreach (var op in Operators(PdfSharp.Pdf.Content.ContentReader.ReadContent(page)))
        {
            switch (op.Name)
            {
                case "BT":
                    y = 0;
                    break;
                case "Tf":
                    size = Number(op.Operands[1]);
                    break;
                case "Td" or "TD":
                    y += Number(op.Operands[1]);
                    break;
                case "Tm":
                    y = Number(op.Operands[5]);
                    break;
                case "Tj" or "TJ" when Math.Abs(size - 7.5) < 0.01:
                    baselines.Add(y);
                    break;
            }
        }
        return baselines;
    }

    private static IEnumerable<PdfSharp.Pdf.Content.Objects.COperator> Operators(
        PdfSharp.Pdf.Content.Objects.CSequence sequence
    )
    {
        foreach (var item in sequence)
        {
            if (item is PdfSharp.Pdf.Content.Objects.COperator op)
                yield return op;
            else if (item is PdfSharp.Pdf.Content.Objects.CSequence nested)
                foreach (var inner in Operators(nested))
                    yield return inner;
        }
    }

    private static double Number(PdfSharp.Pdf.Content.Objects.CObject operand) =>
        operand switch
        {
            PdfSharp.Pdf.Content.Objects.CReal real => real.Value,
            PdfSharp.Pdf.Content.Objects.CInteger integer => integer.Value,
            _ => double.NaN,
        };

    [Fact]
    public void Certificate_without_a_seal_does_not_claim_PAdES_in_its_keywords()
    {
        var result = new PdfSharpCertificateRenderer(Platform).Render(Model(1));

        using var document = PdfReader.Open(new MemoryStream(result.CertificatePdfBytes), PdfDocumentOpenMode.Import);
        Assert.Contains("audit trail", document.Info.Keywords);
        Assert.DoesNotContain("PAdES", document.Info.Keywords);
        Assert.DoesNotContain("PAdES", PdfText.Of(result.CertificatePdfBytes));
    }

    [Fact]
    public void Certificate_is_digitally_signed_when_a_signer_is_configured()
    {
        using var seal = new ThrowawaySealer();

        var result = new PdfSharpCertificateRenderer(Platform, seal.Sealer).Render(
            Model(1) with
            {
                Seal = seal.Sealer.DescribeCertificate(),
            }
        );

        var signed = new SignedPdfInspector(result.CertificatePdfBytes);
        Assert.True(signed.VerifiesOver(signed.SignedBytes, seal.CertificateDer));
        Assert.Equal(
            Convert.ToHexString(SHA256.HashData(result.CertificatePdfBytes)).ToLowerInvariant(),
            result.ChecksumSha256
        );
    }

    [Fact]
    public void Original_and_sealed_hashes_printed_are_the_ones_in_the_model()
    {
        var original = Convert.ToHexString(SHA256.HashData("original"u8)).ToLowerInvariant();
        var sealedHash = Convert.ToHexString(SHA256.HashData("sealed"u8)).ToLowerInvariant();
        var model = Model(1);
        model = model with { Documents = [model.Documents[0] with { HashPre = original, HashPost = sealedHash }] };

        var text = PdfText.Of(new PdfSharpCertificateRenderer(Platform).Render(model).CertificatePdfBytes);

        var compact = string.Concat(text.Where(c => !char.IsWhiteSpace(c)));
        Assert.Contains("Original SHA-256", text);
        Assert.Contains("Sealed SHA-256", text);
        Assert.Contains(original, compact);
        Assert.Contains(sealedHash, compact);
    }

    [Fact]
    public void The_certificate_carries_the_platform_brand_from_settings()
    {
        var renderer = new PdfSharpCertificateRenderer(Platform);

        var result = renderer.Render(Model(1));

        // El Author del PDF va en el diccionario Info, que no se comprime.
        var raw = System.Text.Encoding.Latin1.GetString(result.CertificatePdfBytes);
        Assert.Contains("(TaxOffix)", raw);
        Assert.DoesNotContain("TaxProffice", raw);
    }
}
