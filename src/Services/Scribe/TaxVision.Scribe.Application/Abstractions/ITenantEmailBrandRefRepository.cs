using TaxVision.Scribe.Domain.Projections;

namespace TaxVision.Scribe.Application.Abstractions;

/// <summary>Proyección de la marca de correo de cada oficina, por clave de oficina.</summary>
public interface ITenantEmailBrandRefRepository
{
    Task<TenantEmailBrandRef?> GetByTenantIdAsync(Guid tenantId, CancellationToken ct = default);

    Task AddAsync(TenantEmailBrandRef row, CancellationToken ct = default);
}
