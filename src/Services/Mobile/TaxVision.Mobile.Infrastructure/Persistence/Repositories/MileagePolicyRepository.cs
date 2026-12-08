using Microsoft.EntityFrameworkCore;
using TaxVision.Mobile.Application.Trips.Abstractions;
using TaxVision.Mobile.Domain.Trips;

namespace TaxVision.Mobile.Infrastructure.Persistence.Repositories;

public sealed class MileagePolicyRepository(MobileDbContext db) : IMileagePolicyRepository
{
    public Task<MileagePolicy?> GetAsync(CancellationToken ct) =>
        db.MileagePolicies.FirstOrDefaultAsync(p => p.Id == MileagePolicy.GlobalId, ct);

    public async Task<int> MinimumDaysAsync(CancellationToken ct)
    {
        var years = await db
            .MileagePolicies.AsNoTracking()
            .Where(p => p.Id == MileagePolicy.GlobalId)
            .Select(p => (int?)p.MinimumRetentionYears)
            .FirstOrDefaultAsync(ct);
        return MileagePolicy.DaysFor(years ?? MileagePolicy.DefaultMinimumYears);
    }

    public async Task<IReadOnlyList<MileagePolicyChange>> ListChangesAsync(int take, CancellationToken ct) =>
        await db.MileagePolicyChanges.AsNoTracking().OrderByDescending(c => c.AtUtc).Take(take).ToListAsync(ct);

    public void Add(MileagePolicy policy) => db.MileagePolicies.Add(policy);
}
