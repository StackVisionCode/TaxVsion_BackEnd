using System.Linq.Expressions;
using Microsoft.EntityFrameworkCore;
using TaxVision.Customer.Application.Abstractions;
using TaxVision.Customer.Domain.Customers;
using TaxVision.Customer.Domain.Privacy;
using TaxVision.Customer.Infrastructure.Persistence;
using DomainCustomer = TaxVision.Customer.Domain.Customers.Customer;

namespace TaxVision.Customer.Infrastructure.Erasure;

/// <summary>
/// PB-14: clientes archivados sin actividad. La actividad es la última fecha que guarda Customer (alta, último cambio
/// y archivado); los ya borrados con "Delete client" no entran.
/// </summary>
internal sealed class ArchivedClientReviewStore(CustomerDbContext db) : IArchivedClientReviewStore
{
    public async Task<IReadOnlyList<Guid>> ListTenantsWithStaleArchivedAsync(
        DateTime cutoffUtc,
        CancellationToken ct
    ) =>
        await db
            .Customers.IgnoreQueryFilters()
            .AsNoTracking()
            .Where(StaleSince(cutoffUtc))
            .Select(c => c.TenantId)
            .Distinct()
            .ToListAsync(ct);

    public Task<int> CountStaleArchivedAsync(Guid tenantId, DateTime cutoffUtc, CancellationToken ct) =>
        db
            .Customers.IgnoreQueryFilters()
            .AsNoTracking()
            .Where(c => c.TenantId == tenantId)
            .Where(StaleSince(cutoffUtc))
            .CountAsync(ct);

    public async Task<IReadOnlyList<StaleArchivedClient>> ListStaleArchivedAsync(
        Guid tenantId,
        DateTime cutoffUtc,
        int take,
        CancellationToken ct
    )
    {
        var rows = await db
            .Customers.IgnoreQueryFilters()
            .AsNoTracking()
            .Where(c => c.TenantId == tenantId)
            .Where(StaleSince(cutoffUtc))
            .OrderBy(c => c.ArchivedAtUtc)
            .ThenBy(c => c.Id)
            .Take(take)
            .Select(c => new
            {
                c.Id,
                c.DisplayName,
                c.CreatedAtUtc,
                c.UpdatedAtUtc,
                c.ArchivedAtUtc,
            })
            .ToListAsync(ct);

        return rows.Select(r => new StaleArchivedClient(
                r.Id,
                r.DisplayName,
                r.ArchivedAtUtc,
                new[]
                {
                    r.CreatedAtUtc,
                    r.UpdatedAtUtc ?? DateTime.MinValue,
                    r.ArchivedAtUtc ?? DateTime.MinValue,
                }.Max()
            ))
            .ToList();
    }

    public Task<bool> WasReviewedAsync(Guid tenantId, int period, CancellationToken ct) =>
        db.Set<ArchivedClientReview>()
            .IgnoreQueryFilters()
            .AnyAsync(r => r.TenantId == tenantId && r.Period == period, ct);

    public async Task AddAsync(ArchivedClientReview review, CancellationToken ct) =>
        await db.Set<ArchivedClientReview>().AddAsync(review, ct);

    private static Expression<Func<DomainCustomer, bool>> StaleSince(DateTime cutoffUtc) =>
        c =>
            c.Status == CustomerStatus.Archived
            && c.AnonymizedAtUtc == null
            && c.CreatedAtUtc < cutoffUtc
            && (c.UpdatedAtUtc == null || c.UpdatedAtUtc < cutoffUtc)
            && (c.ArchivedAtUtc == null || c.ArchivedAtUtc < cutoffUtc);
}
