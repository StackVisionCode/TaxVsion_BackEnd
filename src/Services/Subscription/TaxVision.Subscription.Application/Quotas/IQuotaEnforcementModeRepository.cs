using TaxVision.Subscription.Domain.Quotas;

namespace TaxVision.Subscription.Application.Quotas;

/// <summary>Proyección del modo de cada cupo vendible (una fila por clave, sin oficina).</summary>
public interface IQuotaEnforcementModeRepository
{
    Task<QuotaEnforcementModeProjection?> GetForUpdateAsync(string key, CancellationToken ct = default);

    Task<IReadOnlyList<QuotaEnforcementModeProjection>> ListAsync(CancellationToken ct = default);

    Task AddAsync(QuotaEnforcementModeProjection projection, CancellationToken ct = default);
}
