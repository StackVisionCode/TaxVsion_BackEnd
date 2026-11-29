using TaxVision.Signature.Application.Abstractions.Sealing;
using TaxVision.Signature.Domain.Requests;
using TaxVision.Signature.Infrastructure.Sealing.Footer;

namespace TaxVision.Signature.Infrastructure.Sealing;

/// <summary>
/// Textos del Certificate of Completion según el nivel real del sello (inglés, fijos en el PDF). Función pura:
/// sin firma válida no se afirma «PAdES» ni se invita a validar; con certificado autofirmado se dice.
/// Los textos generales usan el nivel más bajo de los documentos; un documento sin nivel cuenta como degradado.
/// </summary>
public sealed class CertificateWording
{
    public const string VerificationNote =
        "Original SHA-256 is the hash of the file uploaded before signing. Sealed SHA-256 is the hash of the sealed PDF. "
        + "To verify a document, recompute the SHA-256 of its sealed PDF and compare it with that document's sealed hash above. "
        + "A match proves that specific document has not been altered since signing.";

    private const string SignedClosing =
        "Upon completion every document was sealed with a digital signature and a SHA-256 integrity hash, listed below, "
        + "so any later change to a sealed file can be detected.";

    private const string HashOnlyClosing =
        "Upon completion a SHA-256 integrity hash of every document was recorded, listed below, so any later change to "
        + "a sealed file can be detected by comparing hashes. The documents do not carry an embedded digital signature.";

    private const string PanelLead = "Every document in this envelope carries this PAdES digital signature.";

    private CertificateWording(CertificateSealState state, SealLevel? lowestLevel)
    {
        State = state;
        LowestLevel = lowestLevel;
    }

    public CertificateSealState State { get; }

    public SealLevel? LowestLevel { get; }

    public bool ShowsSealPanel => State != CertificateSealState.Degraded;

    public string HeaderBadge { get; private init; } = string.Empty;

    public string Keywords { get; private init; } = string.Empty;

    public string AttestationClosing { get; private init; } = string.Empty;

    public string SignatureStandard { get; private init; } = string.Empty;

    public string SealPanelNote { get; private init; } = string.Empty;

    public string LevelRow { get; private init; } = string.Empty;

    public string CertificateTypeRow { get; private init; } = string.Empty;

    public static CertificateWording For(CertificateSealInfo? seal, IReadOnlyList<SealLevel?> levels, string brandName)
    {
        var lowest = Lowest(levels);
        var state = StateOf(seal, lowest);
        if (state == CertificateSealState.Degraded)
            return new(state, lowest)
            {
                HeaderBadge = "LEGAL AUDIT TRAIL  •  ESIGN · UETA",
                Keywords = "e-signature; audit trail; ESIGN; UETA; eIDAS",
                AttestationClosing = HashOnlyClosing,
                SignatureStandard = "SHA-256 integrity hashing",
            };

        var level = $"PAdES {Label(lowest!.Value)}";
        return new(state, lowest)
        {
            HeaderBadge = "LEGAL AUDIT TRAIL  •  ESIGN · UETA · PAdES",
            Keywords = "e-signature; audit trail; ESIGN; UETA; eIDAS; PAdES",
            AttestationClosing = SignedClosing,
            SignatureStandard = $"{level} · {seal!.SignatureAlgorithm}",
            SealPanelNote = PanelNote(state, brandName),
            LevelRow = level,
            CertificateTypeRow =
                state == CertificateSealState.SelfIssued ? "Self-issued" : "Issued by a certificate authority",
        };
    }

    /// <summary>Fila «Seal level» de cada documento.</summary>
    public static string DocumentSealLevel(SealLevel? level) => $"Seal level: {SealLevelValue(level)}";

    public static string SealLevelValue(SealLevel? level) =>
        level is null or SealLevel.Degraded ? "Integrity hash only" : $"PAdES {Label(level.Value)}";

    public const string FooterReferenceNote =
        "The reference printed in the footer of each page is the first 12 characters of that document's Original SHA-256.";

    public const string FooterNotPrinted = "Not printed: the footer area had content on every page";

    public const string FooterSkippedNote =
        "The footer was left out of pages that already had content in the footer area. The document content was not "
        + "moved or resized.";

    /// <summary>Fila «Page footer» de un documento: qué se imprimió. Null en documentos sellados antes de registrarlo.</summary>
    public static string? FooterRowValue(FooterOutcome? footer, string hashPre)
    {
        if (footer is null)
            return null;
        if (footer.Mode == FooterMode.None)
            return "None";
        if (LeftOutOfEveryPage(footer))
            return FooterNotPrinted;

        var reference = FooterText.Fragment(hashPre) is { } fragment
            ? $"Short reference {fragment}"
            : "Completion line";
        return footer.SkippedPages switch
        {
            0 => reference,
            1 => $"{reference} (left out of 1 page)",
            var pages => $"{reference} (left out of {pages} pages)",
        };
    }

    /// <summary>Notas de la sección «Documents» sobre el pie: solo si algún documento lo lleva o tiene páginas sin él.</summary>
    public static IReadOnlyList<string> FooterNotes(IReadOnlyList<FooterOutcome?> footers)
    {
        var notes = new List<string>();
        if (footers.Any(footer => footer?.Mode == FooterMode.Compact && !LeftOutOfEveryPage(footer)))
            notes.Add(FooterReferenceNote);
        if (footers.Any(footer => footer is { Mode: FooterMode.Compact, SkippedPages: > 0 }))
            notes.Add(FooterSkippedNote);
        return notes;
    }

    // Sin el total de páginas (sellado antes de registrarlo) no se afirma que faltó en todas.
    private static bool LeftOutOfEveryPage(FooterOutcome footer) =>
        footer.TotalPages is { } total && total > 0 && footer.SkippedPages >= total;

    public static string Label(SealLevel level) =>
        level switch
        {
            SealLevel.BaselineB => "B-B",
            SealLevel.BaselineT => "B-T",
            SealLevel.BaselineLT => "B-LT",
            _ => "Degraded",
        };

    // Sin documentos no hay nada que afirmar: cuenta como degradado.
    private static SealLevel? Lowest(IReadOnlyList<SealLevel?> levels)
    {
        if (levels.Count == 0)
            return null;
        var lowest = SealLevel.BaselineLT;
        foreach (var level in levels)
        {
            if (level is null)
                return null;
            if (level.Value < lowest)
                lowest = level.Value;
        }
        return lowest;
    }

    private static CertificateSealState StateOf(CertificateSealInfo? seal, SealLevel? lowest)
    {
        if (seal is null || lowest is null or SealLevel.Degraded)
            return CertificateSealState.Degraded;
        return string.Equals(seal.Subject, seal.Issuer, StringComparison.Ordinal)
            ? CertificateSealState.SelfIssued
            : CertificateSealState.CaIssued;
    }

    private static string PanelNote(CertificateSealState state, string brandName) =>
        state == CertificateSealState.SelfIssued
            ? $"{PanelLead} It was created with a certificate issued by {brandName} itself. A PDF reader can confirm "
                + "that a document has not changed since it was sealed, but it will not automatically trust the "
                + "signer's identity."
            : $"{PanelLead} Open a sealed PDF in a PDF reader and use its signature panel to validate it.";
}
