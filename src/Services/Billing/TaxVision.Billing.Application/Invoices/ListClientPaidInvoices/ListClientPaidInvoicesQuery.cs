using BuildingBlocks.Results;
using TaxVision.Billing.Application.Abstractions;

namespace TaxVision.Billing.Application.Invoices.ListClientPaidInvoices;

/// <summary>Facturas cobradas del propio cliente; tenant y cliente salen del token.</summary>
public sealed record ListClientPaidInvoicesQuery(Guid TenantId, Guid CustomerId);

public static class ListClientPaidInvoicesHandler
{
    public static async Task<Result<IReadOnlyList<ClientPaidInvoice>>> Handle(
        ListClientPaidInvoicesQuery query,
        IClientPaidInvoiceReader reader,
        CancellationToken ct
    ) => Result.Success(await reader.ListAsync(query.TenantId, query.CustomerId, ct));
}
