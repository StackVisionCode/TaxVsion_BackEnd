using TaxVision.Subscription.Domain.Usage;

namespace TaxVision.Subscription.Application.Usage;

/// <summary>Proyección del consumo. Lecturas con la oficina explícita (el consumidor corre sin petición HTTP).</summary>
public interface ITenantUsageSummaryRepository
{
    Task<TenantUsageSummary?> GetAsync(Guid tenantId, string key, string periodKey, CancellationToken ct = default);

    /// <summary>La fila del período más reciente de cada clave de la oficina.</summary>
    Task<IReadOnlyList<TenantUsageSummary>> GetLatestPerKeyAsync(Guid tenantId, CancellationToken ct = default);

    Task AddAsync(TenantUsageSummary summary, CancellationToken ct = default);
}
