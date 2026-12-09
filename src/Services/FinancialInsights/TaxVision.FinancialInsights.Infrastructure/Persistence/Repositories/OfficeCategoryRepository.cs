using Microsoft.EntityFrameworkCore;
using TaxVision.FinancialInsights.Application.Imports;
using TaxVision.FinancialInsights.Application.Platform;
using TaxVision.FinancialInsights.Domain.Imports;
using TaxVision.FinancialInsights.Domain.Platform;

namespace TaxVision.FinancialInsights.Infrastructure.Persistence.Repositories;

public sealed class OfficeCategoryRepository(FinancialInsightsDbContext db) : IOfficeCategoryRepository
{
    // Tenant explícito además del filtro global: son pocas filas por oficina.
    public async Task<IReadOnlyList<OfficeCategory>> ListAsync(Guid tenantId, CancellationToken ct) =>
        await db.OfficeCategories.IgnoreQueryFilters().Where(c => c.TenantId == tenantId).ToListAsync(ct);

    public async Task AddAsync(OfficeCategory category, CancellationToken ct) =>
        await db.OfficeCategories.AddAsync(category, ct);
}

public sealed class OfficeCategoryPolicyRepository(FinancialInsightsDbContext db) : IOfficeCategoryPolicyRepository
{
    public Task<OfficeCategoryPolicy?> FindAsync(CancellationToken ct) =>
        db.OfficeCategoryPolicies.FirstOrDefaultAsync(p => p.Id == OfficeCategoryPolicy.SingletonId, ct);

    public async Task AddAsync(OfficeCategoryPolicy policy, CancellationToken ct) =>
        await db.OfficeCategoryPolicies.AddAsync(policy, ct);
}
