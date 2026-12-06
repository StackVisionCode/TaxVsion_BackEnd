using Microsoft.EntityFrameworkCore;
using TaxVision.Auth.Application.Abstractions;
using TaxVision.Auth.Domain.Platform;

namespace TaxVision.Auth.Infrastructure.Persistence.Repositories;

public sealed class PlatformAuthorizationPolicyRepository(AuthDbContext db) : IPlatformAuthorizationPolicyRepository
{
    public Task<PlatformAuthorizationPolicy?> GetAsync(CancellationToken ct) =>
        db.PlatformAuthorizationPolicies.FirstOrDefaultAsync(p => p.Id == PlatformAuthorizationPolicy.GlobalId, ct);

    public Task<PlatformAuthorizationPolicy?> GetReadOnlyAsync(CancellationToken ct) =>
        db
            .PlatformAuthorizationPolicies.AsNoTracking()
            .FirstOrDefaultAsync(p => p.Id == PlatformAuthorizationPolicy.GlobalId, ct);

    public async Task<IReadOnlyList<PlatformAuthorizationPolicyChange>> ListChangesAsync(
        int take,
        CancellationToken ct
    ) =>
        await db
            .PlatformAuthorizationPolicyChanges.AsNoTracking()
            .OrderByDescending(c => c.Version)
            .Take(take)
            .ToListAsync(ct);

    public async Task AddAsync(PlatformAuthorizationPolicy policy, CancellationToken ct) =>
        await db.PlatformAuthorizationPolicies.AddAsync(policy, ct);
}
