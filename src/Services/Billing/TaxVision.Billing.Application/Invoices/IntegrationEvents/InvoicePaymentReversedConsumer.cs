using BuildingBlocks.Common;
using BuildingBlocks.Messaging.PaymentClientIntegrationEvents;
using BuildingBlocks.Persistence;
using Microsoft.Extensions.Logging;
using TaxVision.Billing.Application.Abstractions;
using TaxVision.Billing.Application.Invoices.EnsureInvoicePaymentLink;
using TaxVision.Billing.Domain.Invoices;
using TaxVision.Billing.Domain.ValueObjects;
using Wolverine;

namespace TaxVision.Billing.Application.Invoices.IntegrationEvents;

/// <summary>
/// PW-13: un reembolso o una disputa en el proveedor de la oficina descuenta lo devuelto de la factura que pagó ese
/// cobro. La factura vuelve a deber y el enlace del cliente pasa a cobrar el saldo. Idempotente por el acumulado.
/// </summary>
public static class InvoicePaymentReversedConsumer
{
    public static async Task Handle(
        TenantPaymentReversedIntegrationEvent evt,
        IInvoiceRepository invoices,
        IUnitOfWork unitOfWork,
        IMessageBus bus,
        ICorrelationContext correlation,
        ILogger<Invoice> logger,
        CancellationToken ct
    )
    {
        if (!string.Equals(evt.PurposeKind, "InvoicePayment", StringComparison.OrdinalIgnoreCase))
            return;

        using (
            correlation.Push(
                string.IsNullOrWhiteSpace(evt.CorrelationId) ? evt.EventId.ToString("N") : evt.CorrelationId
            )
        )
        {
            if (!Guid.TryParse(evt.ExternalReferenceId, out var invoiceId))
                return;

            var invoice = await invoices.GetByIdAsync(evt.TenantId, invoiceId, ct);
            if (invoice is null)
                return;

            var reason =
                evt.Kind == "Chargeback" ? "Disputed at the payment provider." : "Refunded at the payment provider.";
            var reversed = invoice.ReverseProviderPayment(
                evt.TenantPaymentId.ToString(),
                evt.TotalReversedCents,
                reason,
                evt.ReversedAtUtc
            );
            if (reversed.IsFailure)
            {
                // El pago no se aplicó a la factura (quedó sin aplicar): no hay nada que descontar aquí.
                logger.LogWarning(
                    "{Kind} of payment {PaymentId} not applied to invoice {InvoiceId}: {Error}.",
                    evt.Kind,
                    evt.TenantPaymentId,
                    invoiceId,
                    reversed.Error.Code
                );
                return;
            }
            if (!reversed.Value)
                return;

            await unitOfWork.SaveChangesAsync(ct);

            if (invoice.Status is InvoiceStatus.Issued or InvoiceStatus.Sent or InvoiceStatus.PartiallyPaid)
            {
                bus.TenantId = evt.TenantId.ToString();
                await bus.PublishAsync(new EnsureInvoicePaymentLinkCommand(evt.TenantId, invoiceId));
            }

            logger.LogInformation(
                "Invoice {InvoiceId} is {Status} after a {Kind} of payment {PaymentId}.",
                invoiceId,
                invoice.Status,
                evt.Kind,
                evt.TenantPaymentId
            );
        }
    }
}
