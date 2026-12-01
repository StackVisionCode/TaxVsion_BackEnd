using Microsoft.EntityFrameworkCore;
using TaxVision.Auth.Application.Abstractions;
using TaxVision.Auth.Domain.ApplicationAccess;

namespace TaxVision.Auth.Infrastructure.Persistence.Repositories;

public sealed class PlatformApplicationAccessPolicyRepository(AuthDbContext db)
    : IPlatformApplicationAccessPolicyRepository
{
    public Task<PlatformApplicationAccessPolicy?> GetAsync(CancellationToken ct = default) =>
        db.PlatformApplicationAccessPolicies.FirstOrDefaultAsync(
            p => p.Id == PlatformApplicationAccessPolicy.GlobalId,
            ct
        );

    public async Task<ApplicationAccessMode?> GetModeAsync(CancellationToken ct = default) =>
        await db
            .PlatformApplicationAccessPolicies.AsNoTracking()
            .Where(p => p.Id == PlatformApplicationAccessPolicy.GlobalId)
            .Select(p => (ApplicationAccessMode?)p.Mode)
            .FirstOrDefaultAsync(ct);

    public async Task<ApplicationAccessMode?> GetPortalAccountLimitModeAsync(CancellationToken ct = default) =>
        await db
            .PlatformApplicationAccessPolicies.AsNoTracking()
            .Where(p => p.Id == PlatformApplicationAccessPolicy.GlobalId)
            .Select(p => (ApplicationAccessMode?)p.PortalAccountLimitMode)
            .FirstOrDefaultAsync(ct);

    public async Task<IReadOnlyList<PlatformApplicationAccessPolicyChange>> ListChangesAsync(
        int take,
        CancellationToken ct = default
    ) =>
        await db
            .PlatformApplicationAccessPolicyChanges.AsNoTracking()
            .OrderByDescending(c => c.AtUtc)
            .Take(take)
            .ToListAsync(ct);

    public async Task AddAsync(PlatformApplicationAccessPolicy policy, CancellationToken ct = default) =>
        await db.PlatformApplicationAccessPolicies.AddAsync(policy, ct);
}
