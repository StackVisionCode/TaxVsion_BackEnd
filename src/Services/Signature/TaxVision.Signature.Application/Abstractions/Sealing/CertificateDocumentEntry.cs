using TaxVision.Signature.Domain.Requests;

namespace TaxVision.Signature.Application.Abstractions.Sealing;

/// <summary>Integrity and participant evidence for one sealed request document.</summary>
public sealed record CertificateDocumentEntry(
    Guid DocumentId,
    int Order,
    string Title,
    string HashPre,
    string HashPost,
    DateTime SealedAtUtc,
    IReadOnlyList<CertificateDocumentSignerEntry> Signers,
    // Nivel real del sello de este documento (null = sellado antes de registrarlo).
    SealLevel? SealLevel = null,
    // Pie impreso en las páginas (null = sellado antes de registrarlo).
    FooterOutcome? Footer = null
);
