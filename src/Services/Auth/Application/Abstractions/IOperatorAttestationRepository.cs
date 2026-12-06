using TaxVision.Auth.Domain.Platform;

namespace TaxVision.Auth.Application.Abstractions;

/// <summary>Un operador activo con su firma más reciente (o ninguna).</summary>
public sealed record OperatorAttestationRow(
    Guid UserId,
    string Name,
    string LastName,
    string Email,
    OperatorAttestation? Latest
);

/// <summary>Firmas del aviso por operador (DV2-22), siempre del tenant de plataforma.</summary>
public interface IOperatorAttestationRepository
{
    Task<OperatorAttestation?> GetAsync(Guid id, CancellationToken ct);

    Task<OperatorAttestation?> FindAsync(Guid userId, Guid noticeVersionId, CancellationToken ct);

    Task<bool> ExistsAsync(Guid userId, Guid noticeVersionId, CancellationToken ct);

    /// <summary>Operadores activos de plataforma con su última firma.</summary>
    Task<IReadOnlyList<OperatorAttestationRow>> ListOperatorsAsync(CancellationToken ct);

    Task AddAsync(OperatorAttestation attestation, CancellationToken ct);
}
