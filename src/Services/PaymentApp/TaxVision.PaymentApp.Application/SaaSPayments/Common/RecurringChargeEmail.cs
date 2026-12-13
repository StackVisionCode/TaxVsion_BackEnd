using System.Globalization;
using BuildingBlocks.Messaging.SubscriptionIntegrationEvents;
using TaxVision.PaymentApp.Application.Abstractions;
using TaxVision.PaymentApp.Domain.ProviderCustomers;
using TaxVision.PaymentApp.Domain.SaaSPayments;

namespace TaxVision.PaymentApp.Application.SaaSPayments.Common;

/// <summary>El correo del cobro automático: lo cobrado, qué fue, con qué tarjeta y, si hubo, el descuento con su
/// etiqueta.</summary>
public static class RecurringChargeEmail
{
    public static async Task<TenantSubscriptionStatusChangedIntegrationEvent> BuildAsync(
        SaaSPayment payment,
        string? methodReference,
        ITenantProviderCustomerRepository customers,
        string? correlationId,
        DateTime nowUtc,
        CancellationToken ct
    )
    {
        var customer = await customers.GetByTenantAndProviderAsync(payment.TenantId, payment.ProviderCode, ct);
        // El método que se cobró puede no ser el predeterminado.
        var card = customer?.SavedMethods.FirstOrDefault(m => m.MethodReference == methodReference);
        return Build(payment, card, correlationId, nowUtc);
    }

    public static TenantSubscriptionStatusChangedIntegrationEvent Build(
        SaaSPayment payment,
        TenantSavedPaymentMethod? card,
        string? correlationId,
        DateTime nowUtc
    )
    {
        var discounted = payment.DiscountSource is not null && payment.DiscountAmountCents is > 0;
        return new TenantSubscriptionStatusChangedIntegrationEvent
        {
            TenantId = payment.TenantId,
            CorrelationId = correlationId,
            TenantSubscriptionId = payment.TargetAggregateId,
            Status = "Active",
            PreviousStatus = "Active",
            Reason = nameof(SubscriptionChangeReason.RecurringChargeSucceeded),
            Amount = Formatted(payment.Amount.AmountCents),
            CardBrand = card?.Brand,
            CardLast4 = card?.Last4,
            DateCharged = nowUtc.ToString("MMMM d, yyyy", CultureInfo.InvariantCulture),
            DateChargedAtUtc = nowUtc,
            ItemDescription = payment.Concept?.DisplayName,
            DiscountAmount = discounted ? Formatted(payment.DiscountAmountCents!.Value) : null,
            DiscountLabel = discounted ? payment.DiscountLabel : null,
        };
    }

    private static string Formatted(long cents) => (cents / 100m).ToString("F2", CultureInfo.InvariantCulture);
}
