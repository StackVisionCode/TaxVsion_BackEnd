using Microsoft.EntityFrameworkCore;
using TaxVision.Mobile.Application.Access.Policy;
using TaxVision.Mobile.Domain.Access;

namespace TaxVision.Mobile.Infrastructure.Persistence.Repositories;

public sealed class MobileAppAccessPolicyRepository(MobileDbContext db) : IMobileAppAccessPolicyRepository
{
    public Task<MobileAppAccessPolicy?> GetAsync(CancellationToken ct) =>
        db.MobileAppAccessPolicies.FirstOrDefaultAsync(p => p.Id == MobileAppAccessPolicy.GlobalId, ct);

    public async Task<MobileAppAccessMode?> GetModeAsync(CancellationToken ct) =>
        await db
            .MobileAppAccessPolicies.AsNoTracking()
            .Where(p => p.Id == MobileAppAccessPolicy.GlobalId)
            .Select(p => (MobileAppAccessMode?)p.Mode)
            .FirstOrDefaultAsync(ct);

    public async Task<IReadOnlyList<MobileAppAccessPolicyChange>> ListChangesAsync(int take, CancellationToken ct) =>
        await db.MobileAppAccessPolicyChanges.AsNoTracking().OrderByDescending(c => c.AtUtc).Take(take).ToListAsync(ct);

    public async Task AddAsync(MobileAppAccessPolicy policy, CancellationToken ct) =>
        await db.MobileAppAccessPolicies.AddAsync(policy, ct);
}
