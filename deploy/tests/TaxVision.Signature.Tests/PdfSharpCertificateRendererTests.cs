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
