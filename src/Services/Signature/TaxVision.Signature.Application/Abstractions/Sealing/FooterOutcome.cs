using TaxVision.Signature.Domain.Requests;

namespace TaxVision.Signature.Application.Abstractions.Sealing;

/// <summary>Resultado del pie de un documento sellado: el modo aplicado y cuántas páginas quedaron sin pie.</summary>
public sealed record FooterOutcome(FooterMode Mode, int SkippedPages);
