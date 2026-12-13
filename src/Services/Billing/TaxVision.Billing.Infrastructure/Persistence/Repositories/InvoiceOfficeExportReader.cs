using Microsoft.EntityFrameworkCore;
using TaxVision.Billing.Application.Invoices.ExportOfficeInvoices;
using TaxVision.Billing.Domain.Invoices;

namespace TaxVision.Billing.Infrastructure.Persistence.Repositories;

/// <summary>
/// CP-08: facturas de la oficina para su exportación. IgnoreQueryFilters + tenant explícito (scope de Wolverine sin
/// tenant ambiental); los borradores eliminados no salen. Solo lectura.
/// </summary>
public sealed class InvoiceOfficeExportReader(BillingDbContext dbContext) : IInvoiceOfficeExportReader
{
    public Task<int> CountAsync(Guid tenantId, CancellationToken ct = default) => Invoices(tenantId).CountAsync(ct);

    public async Task<IReadOnlyList<Invoice>> ReadPageAsync(
        Guid tenantId,
        int pageIndex,
        int pageSize,
        CancellationToken ct = default
    ) =>
        await Invoices(tenantId)
            .Include(i => i.Payments)
            .OrderBy(i => i.CreatedAtUtc)
            .ThenBy(i => i.Id)
            .Skip(pageIndex * pageSize)
            .Take(pageSize)
            .AsSplitQuery()
            .AsNoTracking()
            .ToListAsync(ct);

    private IQueryable<Invoice> Invoices(Guid tenantId) =>
        dbContext.Invoices.IgnoreQueryFilters().Where(i => i.TenantId == tenantId && i.DeletedAtUtc == null);
}
