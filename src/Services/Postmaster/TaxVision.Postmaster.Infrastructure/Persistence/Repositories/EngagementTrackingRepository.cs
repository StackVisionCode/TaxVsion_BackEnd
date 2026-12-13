using Microsoft.EntityFrameworkCore;
using TaxVision.Postmaster.Application.Engagement;
using TaxVision.Postmaster.Domain.Feedback;

namespace TaxVision.Postmaster.Infrastructure.Persistence.Repositories;

public sealed class EngagementTrackingRepository(PostmasterDbContext dbContext) : IEngagementTrackingRepository
{
    public async Task<bool> IsEnabledAsync(Guid tenantId, CancellationToken ct = default) =>
        await dbContext
            .EngagementTrackingSettings.Where(setting => setting.TenantId == tenantId)
            .Select(setting => (bool?)setting.Enabled)
            .SingleOrDefaultAsync(ct)
        ?? true;

    public Task<EngagementTrackingSetting?> GetAsync(Guid tenantId, CancellationToken ct = default) =>
        dbContext.EngagementTrackingSettings.SingleOrDefaultAsync(setting => setting.TenantId == tenantId, ct);

    public async Task AddAsync(EngagementTrackingSetting setting, CancellationToken ct = default) =>
        await dbContext.EngagementTrackingSettings.AddAsync(setting, ct);
}
