using Microsoft.EntityFrameworkCore;
using TaxVision.Subscription.Application.Quotas;
using TaxVision.Subscription.Domain.Quotas;

namespace TaxVision.Subscription.Infrastructure.Persistence.Repositories;

public sealed class QuotaEnforcementModeRepository(SubscriptionDbContext db) : IQuotaEnforcementModeRepository
{
    public Task<QuotaEnforcementModeProjection?> GetForUpdateAsync(string key, CancellationToken ct = default) =>
        db.QuotaEnforcementModes.FirstOrDefaultAsync(projection => projection.Key == key, ct);

    public async Task<IReadOnlyList<QuotaEnforcementModeProjection>> ListAsync(CancellationToken ct = default) =>
        await db.QuotaEnforcementModes.AsNoTracking().ToListAsync(ct);

    public async Task AddAsync(QuotaEnforcementModeProjection projection, CancellationToken ct = default) =>
        await db.QuotaEnforcementModes.AddAsync(projection, ct);
}
