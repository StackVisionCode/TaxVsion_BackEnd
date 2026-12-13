using Microsoft.EntityFrameworkCore;
using TaxVision.Customer.Application.Abstractions;
using TaxVision.Customer.Application.Customers;
using TaxVision.Customer.Domain.Customers;

namespace TaxVision.Customer.Infrastructure.Persistence;

/// <summary>
/// DV2-23b: directorio de la oficina por páginas para el CSV. Mismo aislamiento que <see cref="CustomerReadService"/>
/// (IgnoreQueryFilters + tenant explícito). Del perfil fiscal solo se leen el tipo y los últimos 4: el cifrado nunca.
/// </summary>
public sealed class CustomerDirectoryExportReader(CustomerDbContext db) : ICustomerDirectoryExportReader
{
    public Task<int> CountAsync(Guid tenantId, CustomerStatusFilter status, CancellationToken ct) =>
        Scoped(tenantId, status).CountAsync(ct);

    public async Task<IReadOnlyList<CustomerDirectoryExportRow>> ReadPageAsync(
        Guid tenantId,
        CustomerStatusFilter status,
        int pageIndex,
        int size,
        CancellationToken ct
    )
    {
        var rows = await Scoped(tenantId, status)
            .OrderBy(c => c.DisplayName)
            .ThenBy(c => c.Id)
            .Skip(pageIndex * size)
            .Take(size)
            .Select(c => new
            {
                c.Id,
                c.DisplayName,
                c.Kind,
                c.Status,
                Email = c.PrimaryEmail != null ? c.PrimaryEmail.Value : null,
                Phone = c.PrimaryPhone != null ? c.PrimaryPhone.E164Value : null,
                c.CreatedAtUtc,
            })
            .ToListAsync(ct);
        if (rows.Count == 0)
            return [];

        var ids = rows.Select(r => r.Id).ToList();
        var fiscal = await db
            .CustomerFiscalProfiles.AsNoTracking()
            .IgnoreQueryFilters()
            .Where(f => f.TenantId == tenantId && ids.Contains(f.CustomerId))
            .Select(f => new
            {
                f.CustomerId,
                f.SubjectKind,
                f.TaxIdentifierLast4,
            })
            .ToDictionaryAsync(f => f.CustomerId, ct);
        var assignees = (
            await db
                .CustomerAssignments.AsNoTracking()
                .IgnoreQueryFilters()
                .Where(a => a.TenantId == tenantId && ids.Contains(a.CustomerId))
                .Select(a => new { a.CustomerId, a.UserId })
                .ToListAsync(ct)
        ).ToLookup(a => a.CustomerId, a => a.UserId);

        return rows.Select(r =>
            {
                var profile = fiscal.GetValueOrDefault(r.Id);
                return new CustomerDirectoryExportRow(
                    r.DisplayName,
                    r.Kind,
                    r.Status,
                    r.Email,
                    r.Phone,
                    r.CreatedAtUtc,
                    profile?.SubjectKind,
                    profile?.TaxIdentifierLast4,
                    assignees[r.Id].ToList(),
                    r.Id
                );
            })
            .ToList();
    }

    private IQueryable<Domain.Customers.Customer> Scoped(Guid tenantId, CustomerStatusFilter status)
    {
        var query = db.Customers.AsNoTracking().IgnoreQueryFilters().Where(c => c.TenantId == tenantId);
        return status switch
        {
            CustomerStatusFilter.Active => query.Where(c => c.Status == CustomerStatus.Active),
            CustomerStatusFilter.Inactive => query.Where(c => c.Status == CustomerStatus.Inactive),
            CustomerStatusFilter.Archived => query.Where(c => c.Status == CustomerStatus.Archived),
            CustomerStatusFilter.NotArchived => query.Where(c => c.Status != CustomerStatus.Archived),
            _ => query,
        };
    }
}
