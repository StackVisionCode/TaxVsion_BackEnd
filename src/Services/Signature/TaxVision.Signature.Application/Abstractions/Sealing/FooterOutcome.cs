using TaxVision.Signature.Domain.Requests;

namespace TaxVision.Signature.Application.Abstractions.Sealing;

/// <summary>Resultado del pie de un documento sellado: el modo aplicado, cuántas páginas quedaron sin pie y cuántas
/// tiene el documento (null en resultados de antes de registrarlo).</summary>
public sealed record FooterOutcome(FooterMode Mode, int SkippedPages, int? TotalPages = null);
