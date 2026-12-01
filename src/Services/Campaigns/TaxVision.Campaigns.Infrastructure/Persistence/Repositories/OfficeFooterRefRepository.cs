using Microsoft.EntityFrameworkCore;
using TaxVision.Campaigns.Application.Unsubscribes;
using TaxVision.Campaigns.Domain.Offices;

namespace TaxVision.Campaigns.Infrastructure.Persistence.Repositories;

public sealed class OfficeFooterRefRepository(CampaignsDbContext db) : IOfficeFooterRefRepository
{
    public Task<OfficeFooterRef?> GetAsync(Guid tenantId, CancellationToken ct) =>
        db.OfficeFooterRefs.IgnoreQueryFilters().FirstOrDefaultAsync(o => o.TenantId == tenantId, ct);

    public async Task AddAsync(OfficeFooterRef row, CancellationToken ct) =>
        await db.OfficeFooterRefs.AddAsync(row, ct);
}
