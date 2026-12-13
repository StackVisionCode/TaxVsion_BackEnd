using BuildingBlocks.Messaging.PaymentClientIntegrationEvents;
using TaxVision.PaymentClient.Application.Abstractions;
using TaxVision.PaymentClient.Domain.TenantPayments.Events;
using Wolverine;

namespace TaxVision.PaymentClient.Application.TenantPayments.DomainEventHandlers;

/// <summary>
/// PW-13: el proveedor devolvió o disputó un pago. Avisa a quien cobró (Billing) por el outbox, después del commit.
/// </summary>
public static class TenantPaymentReversedDomainEventHandler
{
    public static async Task<TenantPaymentReversedIntegrationEvent> Handle(
        TenantPaymentReversedDomainEvent reversed,
        ITenantPaymentRepository payments,
        Envelope envelope,
        CancellationToken ct
    )
    {
        var payment =
            await payments.GetByIdAsync(reversed.TenantPaymentId, reversed.TenantId, ct)
            ?? throw new InvalidOperationException(
                $"TenantPayment {reversed.TenantPaymentId} of tenant {reversed.TenantId} does not exist."
            );

        return new TenantPaymentReversedIntegrationEvent
        {
            TenantId = payment.TenantId,
            TenantPaymentId = payment.Id,
            ProviderCode = payment.ProviderCode.ToString(),
            PurposeKind = payment.Purpose.Kind.ToString(),
            ExternalReferenceId = payment.Purpose.ExternalReferenceId,
            Kind = reversed.Kind,
            TotalReversedCents = reversed.TotalReversedCents,
            PaymentAmountCents = payment.Amount.AmountCents,
            Currency = payment.Amount.Currency,
            ReversedAtUtc = reversed.ReversedAtUtc,
            CorrelationId = envelope.CorrelationId,
        };
    }
}
