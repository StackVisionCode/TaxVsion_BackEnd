namespace TaxVision.Billing.Application.Abstractions;

/// <summary>Facturas cobradas de un cliente, para el portal de una oficina cerrada.</summary>
public interface IClientPaidInvoiceReader
{
    /// <summary>Con algún pago y con PDF, la más reciente primero.</summary>
    Task<IReadOnlyList<ClientPaidInvoice>> ListAsync(Guid tenantId, Guid customerId, CancellationToken ct = default);
}

/// <summary><see cref="FileId"/>: PDF vigente en CloudStorage.</summary>
public sealed record ClientPaidInvoice(
    Guid InvoiceId,
    string InvoiceNumber,
    Guid FileId,
    string Currency,
    long TotalCents,
    DateTime CreatedAtUtc
);
