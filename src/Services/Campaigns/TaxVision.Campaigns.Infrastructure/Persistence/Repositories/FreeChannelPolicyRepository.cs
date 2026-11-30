using Microsoft.EntityFrameworkCore;
using TaxVision.Campaigns.Application.FreeChannels.Abstractions;
using TaxVision.Campaigns.Domain.FreeChannels;

namespace TaxVision.Campaigns.Infrastructure.Persistence.Repositories;

public sealed class FreeChannelPolicyRepository(CampaignsDbContext db) : IFreeChannelPolicyRepository
{
    public Task<FreeChannelPolicy?> GetAsync(CancellationToken ct) =>
        db.FreeChannelPolicies.FirstOrDefaultAsync(p => p.Id == FreeChannelPolicy.GlobalId, ct);

    public async Task<FreeChannelLimits?> GetLimitsAsync(CancellationToken ct) =>
        (
            await db.FreeChannelPolicies.AsNoTracking().FirstOrDefaultAsync(p => p.Id == FreeChannelPolicy.GlobalId, ct)
        )?.Limits;

    public async Task<IReadOnlyList<FreeChannelPolicyChange>> ListChangesAsync(int take, CancellationToken ct) =>
        await db.FreeChannelPolicyChanges.AsNoTracking().OrderByDescending(c => c.AtUtc).Take(take).ToListAsync(ct);

    public async Task AddAsync(FreeChannelPolicy policy, CancellationToken ct) =>
        await db.FreeChannelPolicies.AddAsync(policy, ct);
}
