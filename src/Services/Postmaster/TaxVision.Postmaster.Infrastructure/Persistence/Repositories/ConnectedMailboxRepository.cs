using Microsoft.EntityFrameworkCore;
using TaxVision.Postmaster.Application.Abstractions;
using TaxVision.Postmaster.Domain.Projections;

namespace TaxVision.Postmaster.Infrastructure.Persistence.Repositories;

internal sealed class ConnectedMailboxRepository(PostmasterDbContext db) : IConnectedMailboxRepository
{
    public Task<ConnectedMailbox?> GetByAccountIdAsync(Guid tenantId, Guid accountId, CancellationToken ct = default) =>
        db.ConnectedMailboxes.FirstOrDefaultAsync(a => a.TenantId == tenantId && a.AccountId == accountId, ct);

    public Task<ConnectedMailbox?> FindActiveByTenantIdAsync(Guid tenantId, CancellationToken ct = default) =>
        db
            .ConnectedMailboxes.Where(a =>
                a.TenantId == tenantId && a.IsActive && a.OwnershipKnown && a.OwnerUserId == null
            )
            .OrderByDescending(a => a.ConnectedAtUtc)
            .FirstOrDefaultAsync(ct);

    public async Task<IReadOnlyList<ConnectedMailbox>> ListWithUnknownOwnershipAsync(
        int max,
        CancellationToken ct = default
    ) => await db.ConnectedMailboxes.Where(a => !a.OwnershipKnown).OrderBy(a => a.TenantId).Take(max).ToListAsync(ct);

    public async Task<IReadOnlyList<ConnectedMailbox>> ListOfficeMailboxesAsync(
        Guid tenantId,
        CancellationToken ct = default
    ) =>
        await db
            .ConnectedMailboxes.Where(a => a.TenantId == tenantId && a.OwnershipKnown && a.OwnerUserId == null)
            .OrderByDescending(a => a.ConnectedAtUtc)
            .ToListAsync(ct);

    public async Task AddAsync(ConnectedMailbox account, CancellationToken ct = default)
    {
        await db.ConnectedMailboxes.AddAsync(account, ct);
    }
}
