using Microsoft.EntityFrameworkCore;
using TaxVision.Tenant.Application.Brands.Abstractions;
using TaxVision.Tenant.Domain.Brands;

namespace TaxVision.Tenant.Infrastructure.Persistence.Repositories;

// Mismo criterio que el perfil: sin tenant ambiental en Wolverine, se filtra por el tenantId explícito.
public sealed class OfficeEmailBrandingRepository(TenantDbContext db) : IOfficeEmailBrandingRepository
{
    public Task<OfficeEmailBranding?> GetAsync(Guid tenantId, CancellationToken ct) =>
        db.OfficeEmailBrandings.IgnoreQueryFilters().FirstOrDefaultAsync(b => b.TenantId == tenantId, ct);

    public async Task AddAsync(OfficeEmailBranding branding, CancellationToken ct) =>
        await db.OfficeEmailBrandings.AddAsync(branding, ct);
}
