using Microsoft.EntityFrameworkCore;
using TaxVision.Scribe.Application.Abstractions;
using TaxVision.Scribe.Domain.Projections;

namespace TaxVision.Scribe.Infrastructure.Persistence.Repositories;

/// <summary>El render corre con token M2M (sin tenant_id): el aislamiento lo da el parámetro explícito.</summary>
public sealed class TenantEmailBrandRefRepository(ScribeDbContext dbContext) : ITenantEmailBrandRefRepository
{
    public Task<TenantEmailBrandRef?> GetByTenantIdAsync(Guid tenantId, CancellationToken ct = default) =>
        dbContext.TenantEmailBrandRefs.IgnoreQueryFilters().FirstOrDefaultAsync(r => r.TenantId == tenantId, ct);

    public async Task AddAsync(TenantEmailBrandRef row, CancellationToken ct = default) =>
        await dbContext.TenantEmailBrandRefs.AddAsync(row, ct);
}
