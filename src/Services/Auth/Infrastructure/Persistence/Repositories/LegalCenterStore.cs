using BuildingBlocks.Tenancy;
using Microsoft.EntityFrameworkCore;
using TaxVision.Auth.Application.Abstractions;
using TaxVision.Auth.Domain.Terms;

namespace TaxVision.Auth.Infrastructure.Persistence.Repositories;

public sealed class TermsDraftRepository(AuthDbContext db) : ITermsDraftRepository
{
    public async Task AddAsync(TermsDraft draft, CancellationToken ct = default) =>
        await db.TermsDrafts.AddAsync(draft, ct);

    public Task<TermsDraft?> GetByIdAsync(Guid id, CancellationToken ct = default) =>
        db.TermsDrafts.FirstOrDefaultAsync(draft => draft.Id == id, ct);

    public async Task<IReadOnlyList<TermsDraft>> ListAsync(CancellationToken ct = default) =>
        await db.TermsDrafts.AsNoTracking().OrderByDescending(draft => draft.UpdatedAtUtc).ToListAsync(ct);

    public void Remove(TermsDraft draft) => db.TermsDrafts.Remove(draft);
}

public sealed class LegalCenterQueries(AuthDbContext db) : ILegalCenterQueries
{
    public async Task<IReadOnlyList<TermsVersion>> ListVersionsAsync(
        TermsKind? kind,
        string? locale,
        CancellationToken ct = default
    )
    {
        var query = db.TermsVersions.AsNoTracking();
        if (kind is not null)
            query = query.Where(version => version.Kind == kind);
        if (!string.IsNullOrWhiteSpace(locale))
            query = query.Where(version => version.Locale == locale);
        return await query.OrderByDescending(version => version.EffectiveFromUtc).ToListAsync(ct);
    }

    public async Task<IReadOnlyDictionary<Guid, int>> AcceptedOfficeCountsAsync(
        IReadOnlyCollection<Guid> versionIds,
        CancellationToken ct = default
    )
    {
        if (versionIds.Count == 0)
            return new Dictionary<Guid, int>();

        // Lectura de plataforma entre oficinas: solo conteos, sin identidades. Mismas oficinas que el total.
        var activeOffices = db
            .Tenants.AsNoTracking()
            .Where(tenant => tenant.Kind == TenantKind.Customer && tenant.IsActive)
            .Select(tenant => tenant.Id);
        return await db
            .TenantTermsAcceptances.IgnoreQueryFilters()
            .Where(acceptance => versionIds.Contains(acceptance.TermsVersionId))
            .Where(acceptance => activeOffices.Contains(acceptance.TenantId))
            .GroupBy(acceptance => acceptance.TermsVersionId)
            .Select(group => new { group.Key, Offices = group.Select(a => a.TenantId).Distinct().Count() })
            .ToDictionaryAsync(row => row.Key, row => row.Offices, ct);
    }

    public Task<int> ActiveCustomerOfficeCountAsync(CancellationToken ct = default) =>
        db.Tenants.AsNoTracking().CountAsync(tenant => tenant.Kind == TenantKind.Customer && tenant.IsActive, ct);

    public Task<bool> VersionExistsAsync(
        TermsKind kind,
        string locale,
        string version,
        CancellationToken ct = default
    ) =>
        db.TermsVersions.AnyAsync(
            existing => existing.Kind == kind && existing.Locale == locale && existing.Version == version,
            ct
        );
}
