using BuildingBlocks.Common;
using BuildingBlocks.Messaging.DocumentsIntegrationEvents;
using BuildingBlocks.Persistence;
using Microsoft.Extensions.Logging;
using TaxVision.Billing.Application.Abstractions;
using TaxVision.Billing.Domain.Invoices;

namespace TaxVision.Billing.Application.Invoices.IntegrationEvents;

/// <summary>Documents no pudo dejar listo el PDF de una factura: la factura lo anota para que la oficina lo vea y lo
/// vuelva a pedir. Solo generaciones cuyo OwnerType es "Invoice".</summary>
public static class DocumentGenerationFailedConsumer
{
    public static async Task Handle(
        DocumentGenerationFailedIntegrationEvent evt,
        IInvoiceRepository invoices,
        IUnitOfWork unitOfWork,
        ICorrelationContext correlation,
        TimeProvider clock,
        ILogger<Invoice> logger,
        CancellationToken ct
    )
    {
        if (!string.Equals(evt.OwnerType, "Invoice", StringComparison.OrdinalIgnoreCase))
            return;

        using (
            correlation.Push(
                string.IsNullOrWhiteSpace(evt.CorrelationId) ? evt.EventId.ToString("N") : evt.CorrelationId
            )
        )
        {
            var invoice = await invoices.GetByIdAsync(evt.TenantId, evt.OwnerId, ct);
            if (invoice is null || !invoice.MarkPdfFailed(evt.IdempotencyKey, clock.GetUtcNow().UtcDateTime))
                return;

            await unitOfWork.SaveChangesAsync(ct);
            logger.LogWarning("Invoice {InvoiceId} PDF failed: {ErrorCode}.", invoice.Id, evt.ErrorCode);
        }
    }
}
