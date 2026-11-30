using TaxVision.Signature.Domain.Quota;

namespace TaxVision.Signature.Application.Quota.Policy;

/// <summary>La única fila de la política de la cuota de firmas y su historial.</summary>
public interface ISignatureQuotaPolicyRepository
{
    /// <summary>La política para cambiarla. Null si nunca se cambió (rige <c>Measure</c>).</summary>
    Task<SignatureQuotaPolicy?> GetAsync(CancellationToken ct);

    /// <summary>Solo el modo vigente, sin seguimiento (lectura de la caché).</summary>
    Task<SignatureQuotaMode?> GetModeAsync(CancellationToken ct);

    /// <summary>Últimos cambios, lo más nuevo primero.</summary>
    Task<IReadOnlyList<SignatureQuotaPolicyChange>> ListChangesAsync(int take, CancellationToken ct);

    Task AddAsync(SignatureQuotaPolicy policy, CancellationToken ct);
}
