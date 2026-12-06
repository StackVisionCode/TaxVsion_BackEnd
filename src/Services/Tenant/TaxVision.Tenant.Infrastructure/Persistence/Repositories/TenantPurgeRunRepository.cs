using Microsoft.EntityFrameworkCore;
using TaxVision.Tenant.Application.Purge;
using TaxVision.Tenant.Domain.Purge;

namespace TaxVision.Tenant.Infrastructure.Persistence.Repositories;

public sealed class TenantPurgeRunRepository(TenantDbContext db) : ITenantPurgeRunRepository
{
    public async Task AddAsync(TenantPurgeRun run, CancellationToken ct = default) =>
        await db.Set<TenantPurgeRun>().AddAsync(run, ct);

    public Task<TenantPurgeRun?> GetByIdAsync(Guid runId, CancellationToken ct = default) =>
        db.Set<TenantPurgeRun>().Include(r => r.Steps).FirstOrDefaultAsync(r => r.Id == runId, ct);

    public Task<TenantPurgeRun?> GetByTenantAsync(Guid tenantId, CancellationToken ct = default) =>
        db.Set<TenantPurgeRun>().Include(r => r.Steps).FirstOrDefaultAsync(r => r.TenantId == tenantId, ct);

    public async Task<IReadOnlyList<Guid>> ListRetryDueAsync(
        DateTime lastRequestedBefore,
        Guid? after,
        int take,
        CancellationToken ct = default
    )
    {
        var query = db.Set<TenantPurgeRun>()
            .AsNoTracking()
            .Where(r =>
                r.StalledAtUtc == null
                && r.LastRequestedAtUtc <= lastRequestedBefore
                && r.Steps.Any(s => s.CompletedAtUtc == null)
            );
        if (after is { } last)
            query = query.Where(r => r.Id.CompareTo(last) > 0);

        return await query.OrderBy(r => r.Id).Select(r => r.Id).Take(take).ToListAsync(ct);
    }
}
