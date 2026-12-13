using Microsoft.EntityFrameworkCore;
using TaxVision.Auth.Application.Abstractions;
using TaxVision.Auth.Domain.Terms;

namespace TaxVision.Auth.Infrastructure.Persistence.Repositories;

public sealed class UserTermsAcceptanceRepository(AuthDbContext db) : IUserTermsAcceptanceRepository
{
    public async Task AddAsync(UserTermsAcceptance acceptance, CancellationToken ct = default) =>
        await db.UserTermsAcceptances.AddAsync(acceptance, ct);

    public Task<UserTermsAcceptance?> GetByVersionAsync(
        Guid tenantId,
        Guid userId,
        Guid termsVersionId,
        CancellationToken ct = default
    ) =>
        Of(tenantId)
            .FirstOrDefaultAsync(
                acceptance => acceptance.UserId == userId && acceptance.TermsVersionId == termsVersionId,
                ct
            );

    public async Task<IReadOnlyDictionary<Guid, UserTermsAcceptance>> GetLatestAsync(
        Guid tenantId,
        IReadOnlyCollection<Guid> userIds,
        TermsKind kind,
        CancellationToken ct = default
    )
    {
        // Una persona acepta muy pocas versiones: se elige la última en memoria.
        var rows = await Of(tenantId)
            .Where(acceptance => acceptance.Kind == kind && userIds.Contains(acceptance.UserId))
            .ToListAsync(ct);
        return rows.GroupBy(acceptance => acceptance.UserId)
            .ToDictionary(group => group.Key, group => group.MaxBy(acceptance => acceptance.AcceptedAtUtc)!);
    }

    public async Task<IReadOnlyDictionary<Guid, int>> CountByVersionAsync(
        IReadOnlyCollection<Guid> termsVersionIds,
        CancellationToken ct = default
    ) =>
        await db
            // IgnoreQueryFilters: el centro legal cuenta las personas de todas las oficinas
            .UserTermsAcceptances.IgnoreQueryFilters()
            .Where(acceptance => termsVersionIds.Contains(acceptance.TermsVersionId))
            .GroupBy(acceptance => acceptance.TermsVersionId)
            .Select(group => new { group.Key, Count = group.Count() })
            .ToDictionaryAsync(group => group.Key, group => group.Count, ct);

    private IQueryable<UserTermsAcceptance> Of(Guid tenantId) =>
        db
            // IgnoreQueryFilters: el middleware no tiene filtro por oficina; va en el predicado
            .UserTermsAcceptances.IgnoreQueryFilters()
            .AsNoTracking()
            .Where(acceptance => acceptance.TenantId == tenantId);
}
