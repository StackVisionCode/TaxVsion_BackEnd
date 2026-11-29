using TaxVision.Signature.Application.Abstractions.Sealing;
using TaxVision.Signature.Domain.Requests;
using TaxVision.Signature.Infrastructure.Sealing;

namespace TaxVision.Signature.Tests.Sealing;

/// <summary>El Certificate of Completion solo afirma lo que es cierto según el nivel real del sello.</summary>
public sealed class CertificateWordingTests
{
    private const string Brand = "TaxOffix";

    private static readonly CertificateSealInfo SelfIssued = new(
        "CN=TaxOffix Signature Service, O=TaxOffix, C=US",
        "CN=TaxOffix Signature Service, O=TaxOffix, C=US",
        "0098272DF02BB7964D",
        "sha256RSA (3072-bit)",
        DateTime.UtcNow.AddYears(5)
    );

    private static readonly CertificateSealInfo CaIssued = SelfIssued with
    {
        Issuer = "CN=Example Document Signing CA, O=Example Trust, C=US",
    };

    [Fact]
    public void Degraded_seal_never_mentions_PAdES_or_validation()
    {
        var wording = CertificateWording.For(null, [SealLevel.Degraded], Brand);

        var text = General(wording);
        Assert.DoesNotContain("PAdES", text);
        Assert.DoesNotContain("validat", text, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("sealed with a digital signature", wording.AttestationClosing);
        Assert.Contains("do not carry an embedded digital signature", wording.AttestationClosing);
        Assert.False(wording.ShowsSealPanel);
    }

    [Fact]
    public void Self_issued_certificate_is_described_as_self_issued()
    {
        var wording = CertificateWording.For(SelfIssued, [SealLevel.BaselineT], Brand);

        Assert.Equal(CertificateSealState.SelfIssued, wording.State);
        Assert.Equal("Self-issued", wording.CertificateTypeRow);
        Assert.Contains($"issued by {Brand} itself", wording.SealPanelNote);
        Assert.Contains("will not automatically trust the signer's identity", wording.SealPanelNote);
    }

    [Fact]
    public void Validation_invitation_appears_only_with_a_ca_issued_certificate()
    {
        var selfIssued = CertificateWording.For(SelfIssued, [SealLevel.BaselineT], Brand);
        var caIssued = CertificateWording.For(CaIssued, [SealLevel.BaselineT], Brand);

        Assert.DoesNotContain("validate it", General(selfIssued));
        Assert.DoesNotContain("Adobe", General(selfIssued));
        Assert.Contains("validate it", caIssued.SealPanelNote);
        Assert.DoesNotContain("Adobe", General(caIssued));
        Assert.Equal("Issued by a certificate authority", caIssued.CertificateTypeRow);
    }

    [Fact]
    public void Level_text_is_the_real_level_of_the_document()
    {
        var wording = CertificateWording.For(SelfIssued, [SealLevel.BaselineB], Brand);

        Assert.Equal("PAdES B-B", wording.LevelRow);
        Assert.Equal("PAdES B-B · sha256RSA (3072-bit)", wording.SignatureStandard);
        Assert.Equal("Seal level: PAdES B-T", CertificateWording.DocumentSealLevel(SealLevel.BaselineT));
        Assert.Equal("Seal level: Integrity hash only", CertificateWording.DocumentSealLevel(SealLevel.Degraded));
        Assert.Equal("Seal level: Integrity hash only", CertificateWording.DocumentSealLevel(null));
    }

    [Fact]
    public void Mixed_levels_use_the_lowest_level_in_the_general_texts()
    {
        var mixed = CertificateWording.For(SelfIssued, [SealLevel.BaselineT, SealLevel.BaselineB], Brand);
        var withDegraded = CertificateWording.For(SelfIssued, [SealLevel.BaselineT, SealLevel.Degraded], Brand);
        var withLegacy = CertificateWording.For(SelfIssued, [SealLevel.BaselineT, null], Brand);

        Assert.Equal("PAdES B-B", mixed.LevelRow);
        Assert.Equal(CertificateSealState.Degraded, withDegraded.State);
        Assert.DoesNotContain("PAdES", General(withDegraded));
        Assert.Equal(CertificateSealState.Degraded, withLegacy.State);
    }

    [Fact]
    public void Footer_row_says_what_was_printed()
    {
        const string hash = "5727c450e597494e6edc571e32814a9ec4f191bc52a259d4600d35c3538e2a4c";

        Assert.Equal(
            "Short reference 5727 c450 e597…",
            CertificateWording.FooterRowValue(new FooterOutcome(FooterMode.Compact, 0), hash)
        );
        Assert.Equal(
            "Short reference 5727 c450 e597… (left out of 2 pages)",
            CertificateWording.FooterRowValue(new FooterOutcome(FooterMode.Compact, 2), hash)
        );
        Assert.Equal("None", CertificateWording.FooterRowValue(new FooterOutcome(FooterMode.None, 0), hash));
        // Documentos sellados antes de registrar el pie: no se afirma nada.
        Assert.Null(CertificateWording.FooterRowValue(null, hash));
    }

    [Fact]
    public void Reference_note_appears_only_when_a_footer_was_printed()
    {
        const string reference =
            "The reference printed in the footer of each page is the first 12 characters of that document's Original SHA-256.";
        const string skipped =
            "The footer was left out of pages that already had content in the footer area. The document content was not moved or resized.";

        Assert.Empty(CertificateWording.FooterNotes([new FooterOutcome(FooterMode.None, 0), null]));
        Assert.Equal([reference], CertificateWording.FooterNotes([new FooterOutcome(FooterMode.Compact, 0)]));
        Assert.Equal(
            [reference, skipped],
            CertificateWording.FooterNotes([
                new FooterOutcome(FooterMode.Compact, 1),
                new FooterOutcome(FooterMode.None, 0),
            ])
        );
    }

    // H5: si la franja tenía contenido en todas las páginas, no se imprimió pie ni referencia.
    [Fact]
    public void A_footer_left_out_of_every_page_is_reported_as_not_printed()
    {
        const string hash = "3d31c226df0d494e6edc571e32814a9ec4f191bc52a259d4600d35c3538e2a4c";
        const string reference =
            "The reference printed in the footer of each page is the first 12 characters of that document's Original SHA-256.";
        const string skipped =
            "The footer was left out of pages that already had content in the footer area. The document content was not moved or resized.";

        Assert.Equal(
            "Not printed: the footer area had content on every page",
            CertificateWording.FooterRowValue(new FooterOutcome(FooterMode.Compact, 2, TotalPages: 2), hash)
        );
        Assert.Equal(
            "Short reference 3d31 c226 df0d… (left out of 1 page)",
            CertificateWording.FooterRowValue(new FooterOutcome(FooterMode.Compact, 1, TotalPages: 2), hash)
        );
        Assert.Equal(
            [skipped],
            CertificateWording.FooterNotes([new FooterOutcome(FooterMode.Compact, 2, TotalPages: 2)])
        );
        Assert.Equal(
            [reference, skipped],
            CertificateWording.FooterNotes([
                new FooterOutcome(FooterMode.Compact, 2, TotalPages: 2),
                new FooterOutcome(FooterMode.Compact, 0, TotalPages: 1),
            ])
        );
    }

    // Textos generales del certificado (no los de cada documento).
    private static string General(CertificateWording wording) =>
        string.Join(
            "\n",
            wording.HeaderBadge,
            wording.Keywords,
            wording.AttestationClosing,
            wording.SignatureStandard,
            wording.ShowsSealPanel ? wording.SealPanelNote : string.Empty,
            wording.ShowsSealPanel ? wording.LevelRow : string.Empty
        );
}
