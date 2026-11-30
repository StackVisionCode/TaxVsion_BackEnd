using TaxVision.Signature.Domain.Requests;

namespace TaxVision.Signature.Application.Abstractions;

/// <summary>Documento sellado que coincide con un hash: solo lo que puede ver quien verifica.</summary>
public sealed record SealedDocumentMatch(
    string? OfficeName,
    DateTime SealedAtUtc,
    string RequestReference,
    SealLevel? SealLevel
);

/// <summary>
/// Búsqueda de solo lectura, sin sesión, de un documento sellado por una oficina concreta. La oficina la pone el
/// llamador (sale del subdominio); nunca se busca en todas.
/// </summary>
public interface ISealedDocumentLookup
{
    Task<SealedDocumentMatch?> FindSealedAsync(Guid tenantId, string sealedSha256, CancellationToken ct);
}
