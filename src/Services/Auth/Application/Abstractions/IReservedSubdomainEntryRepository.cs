using TaxVision.Auth.Domain.TenantDomains;

namespace TaxVision.Auth.Application.Abstractions;

/// <summary>Lista extra de subdominios reservados (consola).</summary>
public interface IReservedSubdomainEntryRepository
{
    Task<IReadOnlyList<ReservedSubdomainEntry>> ListAsync(CancellationToken ct);

    Task<ReservedSubdomainEntry?> GetByIdAsync(Guid id, CancellationToken ct);

    /// <summary>True si algún nombre extra tiene el mismo esqueleto que el slug.</summary>
    Task<bool> MatchesAsync(string slug, CancellationToken ct);

    Task AddAsync(ReservedSubdomainEntry entry, CancellationToken ct);

    void Remove(ReservedSubdomainEntry entry);
}
