using BuildingBlocks.Tenancy;
using Microsoft.EntityFrameworkCore;
using TaxVision.Auth.Application.Abstractions;
using TaxVision.Auth.Domain.TenantDomains;

namespace TaxVision.Auth.Infrastructure.Persistence.Repositories;

// Lista global (sin tenant): la usan el onboarding, el CRM y la consola.
public sealed class ReservedSubdomainEntryRepository(AuthDbContext db) : IReservedSubdomainEntryRepository
{
    public async Task<IReadOnlyList<ReservedSubdomainEntry>> ListAsync(CancellationToken ct) =>
        await db.ReservedSubdomainEntries.AsNoTracking().OrderBy(entry => entry.Slug).ToListAsync(ct);

    public Task<ReservedSubdomainEntry?> GetByIdAsync(Guid id, CancellationToken ct) =>
        db.ReservedSubdomainEntries.FirstOrDefaultAsync(entry => entry.Id == id, ct);

    public Task<bool> MatchesAsync(string slug, CancellationToken ct)
    {
        var skeleton = ReservedSubdomainNames.Skeleton(slug);
        return db.ReservedSubdomainEntries.AnyAsync(entry => entry.Skeleton == skeleton, ct);
    }

    public async Task AddAsync(ReservedSubdomainEntry entry, CancellationToken ct) =>
        await db.ReservedSubdomainEntries.AddAsync(entry, ct);

    public void Remove(ReservedSubdomainEntry entry) => db.ReservedSubdomainEntries.Remove(entry);
}
