using Microsoft.EntityFrameworkCore;
using TaxVision.Customer.Application.Abstractions;
using TaxVision.Customer.Infrastructure.Persistence;

namespace TaxVision.Customer.Infrastructure.Exports;

/// <summary>Cifrados de una página de clientes. Mismo aislamiento que el directorio: tenant explícito.</summary>
public sealed class TaxIdentifierCipherReader(CustomerDbContext db) : ITaxIdentifierCipherReader
{
    public async Task<IReadOnlyDictionary<Guid, byte[]>> ReadAsync(
        Guid tenantId,
        IReadOnlyCollection<Guid> customerIds,
        CancellationToken ct
    ) =>
        await db
            // IgnoreQueryFilters: la oficina del token va en el predicado
            .CustomerFiscalProfiles.AsNoTracking()
            .IgnoreQueryFilters()
            .Where(f => f.TenantId == tenantId && customerIds.Contains(f.CustomerId) && f.TaxIdentifierCipher != null)
            .Select(f => new { f.CustomerId, f.TaxIdentifierCipher })
            .ToDictionaryAsync(f => f.CustomerId, f => f.TaxIdentifierCipher!, ct);

    public async Task<ILookup<Guid, RelatedTaxIdentifier>> ReadRelatedAsync(
        Guid tenantId,
        IReadOnlyCollection<Guid> customerIds,
        CancellationToken ct
    )
    {
        var rows = await db
            // IgnoreQueryFilters: la oficina del token va en el predicado
            .CustomerRelations.AsNoTracking()
            .IgnoreQueryFilters()
            .Where(r => r.TenantId == tenantId && customerIds.Contains(r.CustomerId) && r.FiscalProfile != null)
            .Select(r => new
            {
                r.CustomerId,
                r.Name,
                r.RelationshipKind,
                r.Purposes,
                r.IsActive,
                Email = r.PrimaryEmail != null ? r.PrimaryEmail.Value : null,
                Phone = r.PrimaryPhone != null ? r.PrimaryPhone.E164Value : null,
                r.FiscalProfile!.TaxIdentifierCipher,
            })
            .ToListAsync(ct);
        return rows.Select(r => new RelatedTaxIdentifier(
                r.CustomerId,
                r.Name.DisplayName,
                r.RelationshipKind,
                r.Purposes,
                r.IsActive,
                r.Email,
                r.Phone,
                r.TaxIdentifierCipher
            ))
            .OrderBy(r => r.Name, StringComparer.OrdinalIgnoreCase)
            .ToLookup(r => r.CustomerId);
    }
}
