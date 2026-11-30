using TaxVision.PaymentApp.Application.Abstractions.Payments;
using TaxVision.PaymentApp.Domain.ValueObjects;

namespace TaxVision.PaymentApp.Application.SubscriptionRenewalCheckouts.Commands;

/// <summary>Crea la sesión de checkout hosteada para una renovación/reactivación self-service de la
/// suscripción base (tenant sin método en archivo cuya suscripción cayó en lapso). Molde:
/// <c>CreateSeatsCheckoutCommand</c>; <c>RenewalIntentId</c> viaja como <c>SaaSPayment.TargetAggregateId</c>.</summary>
public sealed record CreateSubscriptionRenewalCheckoutCommand(
    Guid TenantId,
    Guid RenewalIntentId,
    long AmountCents,
    string Currency,
    string PayerEmail,
    string SuccessUrl,
    string CancelUrl,
    string IdempotencyKey,
    PaymentProviderCode Provider = PaymentProviderCode.Stripe,
    PaymentMethodKind Method = PaymentMethodKind.Card,
    /// <summary>SEC-M1.C — firma HMAC emitida por Subscription (ver CreateSeatsCheckoutCommand).</summary>
    string? AmountSignature = null,
    // Descuento vigente de la suscripción que ya va restado en AmountCents, y su fuente (Code | Admin).
    long? DiscountAmountCents = null,
    string? DiscountSource = null,
    string? DiscountLabel = null,
    // Pago de lo vencido: una línea por cosa (plan, asientos, add-ons) para el recibo.
    IReadOnlyList<BuildingBlocks.Messaging.PaymentAppIntegrationEvents.SaaSChargeLine>? Lines = null,
    // El descuento como datos, para el recibo en el idioma de la oficina.
    BuildingBlocks.Contracts.Discounts.ChargeDiscountTerms? DiscountTerms = null
);

public sealed record SubscriptionRenewalCheckoutResponse(
    Guid PaymentId,
    string CheckoutUrl,
    string ProviderSessionId,
    DateTime ExpiresAtUtc
);
