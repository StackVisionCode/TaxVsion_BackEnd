namespace TaxVision.Signature.Application.Abstractions.Sealing;

/// <summary>Pure evidence model rendered independently from EF entities.</summary>
public sealed record CertificateOfCompletionModel(
    Guid SignatureRequestId,
    string Title,
    string Category,
    DateTime CreatedAtUtc,
    DateTime CompletedAtUtc,
    IReadOnlyList<CertificateSignerEntry> SignersGlobal,
    IReadOnlyList<CertificateDocumentEntry> Documents,
    string? IssuerName = null,
    byte[]? PlatformLogo = null,
    byte[]? TenantLogo = null,
    CertificatePreparerEntry? Preparer = null,
    // Cert que selló los documentos (null si el sellado CMS está degradado): alimenta el panel "Digital seal".
    CertificateSealInfo? Seal = null,
    // Zona de los campos Date (P8), solo en solicitudes con zona congelada: "Chicago time, GMT-6".
    string? DateFieldsZone = null,
    // ID público de la solicitud y página /verify de la oficina (null si no se conoce su subdominio).
    string? RequestReference = null,
    string? VerificationUrl = null
);
