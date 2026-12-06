using TaxVision.Tenant.Domain.Purge;

namespace TaxVision.Tenant.Application.Purge;

public interface ITenantPurgeRunRepository
{
    Task AddAsync(TenantPurgeRun run, CancellationToken ct = default);

    /// <summary>La corrida con sus pasos.</summary>
    Task<TenantPurgeRun?> GetByIdAsync(Guid runId, CancellationToken ct = default);

    Task<TenantPurgeRun?> GetByTenantAsync(Guid tenantId, CancellationToken ct = default);

    /// <summary>Corridas sin estancar con algún paso pendiente y último pedido anterior a la fecha, por id.</summary>
    Task<IReadOnlyList<Guid>> ListRetryDueAsync(
        DateTime lastRequestedBefore,
        Guid? after,
        int take,
        CancellationToken ct = default
    );
}
