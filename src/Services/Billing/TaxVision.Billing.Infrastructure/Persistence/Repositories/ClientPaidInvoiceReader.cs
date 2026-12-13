using Microsoft.EntityFrameworkCore;
using TaxVision.Billing.Application.Abstractions;
using TaxVision.Billing.Domain.ValueObjects;
using TaxVision.Billing.Infrastructure.Persistence.Configurations;

namespace TaxVision.Billing.Infrastructure.Persistence.Repositories;

/// <summary>IgnoreQueryFilters + tenant explícito, como los demás lectores que corren en un scope de Wolverine.</summary>
public sealed class ClientPaidInvoiceReader(BillingDbContext dbContext) : IClientPaidInvoiceReader
{
    public async Task<IReadOnlyList<ClientPaidInvoice>> ListAsync(
        Guid tenantId,
        Guid customerId,
        CancellationToken ct = default
    ) =>
        // IgnoreQueryFilters: corre en un scope de Wolverine sin oficina; filtra por oficina y cliente aquí mismo.
        await dbContext
            .Invoices.IgnoreQueryFilters()
            .AsNoTracking()
            .Where(i =>
                i.TenantId == tenantId
                && i.CustomerId == customerId
                && i.DeletedAtUtc == null
                && i.InvoiceNumber != null
                && (i.Status == InvoiceStatus.Paid || i.Status == InvoiceStatus.PartiallyPaid)
                && (i.PaidPdfFileId != null || i.PdfFileId != null)
            )
            .OrderByDescending(i => i.InvoiceNumber)
            .Select(i => new ClientPaidInvoice(
                i.Id,
                i.InvoiceNumber!,
                (i.PaidPdfFileId ?? i.PdfFileId)!.Value,
                i.Currency,
                EF.Property<long>(i, InvoiceCentsColumns.Total),
                i.CreatedAtUtc
            ))
            .ToListAsync(ct);
}
