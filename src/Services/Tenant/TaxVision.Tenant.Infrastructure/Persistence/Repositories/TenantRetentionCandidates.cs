using Microsoft.EntityFrameworkCore;
using TaxVision.Tenant.Application.Tenants.Abstractions;
using TaxVision.Tenant.Domain.Enums;

namespace TaxVision.Tenant.Infrastructure.Persistence.Repositories;

/// <summary>Página de oficinas cerradas con un paso de retención posible (V2-F5-L09).</summary>
public sealed class TenantRetentionCandidates(TenantDbContext db) : ITenantRetentionCandidates
{
    public async Task<IReadOnlyList<Guid>> ListDueAsync(
        DateTime purgeOnOrBefore,
        Guid? after,
        int take,
        CancellationToken ct = default
    )
    {
        var query = db
            .Tenants.AsNoTracking()
            .Where(t =>
                t.Status == EnumTenantStatus.TenantStatus.Closed
                && t.PurgeScheduledAtUtc != null
                && t.PurgeScheduledAtUtc <= purgeOnOrBefore
                && t.PurgeRequestedAtUtc == null
            );
        if (after is { } last)
            query = query.Where(t => t.Id.CompareTo(last) > 0);

        return await query.OrderBy(t => t.Id).Select(t => t.Id).Take(take).ToListAsync(ct);
    }
}
