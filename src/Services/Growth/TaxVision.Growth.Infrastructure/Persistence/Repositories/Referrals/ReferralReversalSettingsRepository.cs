using Microsoft.EntityFrameworkCore;
using TaxVision.Referrals.Application.Abstractions;
using TaxVision.Referrals.Domain.Rewards;

namespace TaxVision.Growth.Infrastructure.Persistence.Repositories.Referrals;

public sealed class ReferralReversalSettingsRepository(GrowthDbContext db) : IReferralReversalSettingsRepository
{
    public Task<ReferralReversalSettings?> GetAsync(CancellationToken ct = default) =>
        db
            .ReferralReversalSettings.AsNoTracking()
            .SingleOrDefaultAsync(settings => settings.Id == ReferralReversalSettings.SingletonId, ct);

    public Task<ReferralReversalSettings?> GetForUpdateAsync(CancellationToken ct = default) =>
        db.ReferralReversalSettings.SingleOrDefaultAsync(
            settings => settings.Id == ReferralReversalSettings.SingletonId,
            ct
        );

    public async Task AddAsync(ReferralReversalSettings settings, CancellationToken ct = default) =>
        await db.ReferralReversalSettings.AddAsync(settings, ct);
}
