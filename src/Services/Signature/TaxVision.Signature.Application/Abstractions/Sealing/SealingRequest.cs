using TaxVision.Signature.Domain.Requests;

namespace TaxVision.Signature.Application.Abstractions.Sealing;

/// <summary>
/// Datos de entrada del sellado: bytes del PDF original + campos a estampar. El engine
/// no ve la BD ni el aggregate.
/// </summary>
public sealed record SealingRequest(
    byte[] OriginalPdfBytes,
    IReadOnlyList<SealedFieldRender> Fields,
    string DocumentHashPre,
    string AuditFooter,
    StampStyle Style,
    FooterMode FooterMode = FooterMode.Compact,
    // Solo en el último intento: si el TSA sigue caído, se sella sin sello de tiempo (B-B).
    bool AllowSealWithoutTimestamp = false
);

/// <summary>Salida del sellado: PDF resultante, su hash SHA-256 en hex-lowercase y el nivel real del sello.</summary>
public sealed record SealingResult(
    byte[] SealedPdfBytes,
    string ChecksumSha256,
    SealLevel SealLevel = SealLevel.Degraded,
    FooterOutcome? Footer = null
);
