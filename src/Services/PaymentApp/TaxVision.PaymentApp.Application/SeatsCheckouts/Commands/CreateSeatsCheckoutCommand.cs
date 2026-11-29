using TaxVision.PaymentApp.Application.Abstractions.Payments;
using TaxVision.PaymentApp.Domain.ValueObjects;

namespace TaxVision.PaymentApp.Application.SeatsCheckouts.Commands;

/// <summary>
/// Crea (o replay idempotente) una sesión de checkout hosteada para comprar asientos extra, cuando el tenant
/// NO tiene método de pago en archivo. Molde: <c>CreateOnboardingCheckoutCommand</c>, pero más simple — el
/// tenant YA existe y Subscription (dueño del precio de asiento) ya resolvió el total prorrateado, así que
/// acá NO se resuelve precio ni promociones: llega <see cref="AmountCents"/>/<see cref="Currency"/> listos.
/// <see cref="SeatPurchaseIntentId"/> viaja como <c>TargetAggregateId</c> del pago y correlaciona el webhook
/// con la intención de Subscription que aprovisiona los asientos.
/// </summary>
public sealed record CreateSeatsCheckoutCommand(
    Guid TenantId,
    Guid SeatPurchaseIntentId,
    long AmountCents,
    string Currency,
    string PayerEmail,
    string SuccessUrl,
    string CancelUrl,
    string IdempotencyKey,
    /// <summary>Unidades y precio unitario del cobro, para el recibo. Opcionales: solo los llevan los
    /// cobros que tienen algo que contar, y PaymentApp los descarta si no cuadran con el importe.</summary>
    int? Quantity = null,
    long? UnitAmountCents = null,
    PaymentProviderCode Provider = PaymentProviderCode.Stripe,
    PaymentMethodKind Method = PaymentMethodKind.Card,
    /// <summary>SEC-M1.C — firma HMAC emitida por Subscription que PaymentApp verifica antes de abrir
    /// el checkout. Vacía durante rolling deploy; con <c>RejectUnsigned=true</c> en prod se vuelve requerida.</summary>
    string? AmountSignature = null,
    // Descuento vigente de la suscripción que ya va restado en AmountCents, y su fuente (Code | Admin).
    long? DiscountAmountCents = null,
    string? DiscountSource = null,
    string? DiscountLabel = null,
    // PRC-03: la línea del recibo (tipo de asiento, cantidad, ciclo y fin del prorrateo). Se descarta si no cuadra.
    IReadOnlyList<BuildingBlocks.Messaging.PaymentAppIntegrationEvents.SaaSChargeLine>? Lines = null,
    // El descuento como datos, para el recibo en el idioma de la oficina.
    BuildingBlocks.Contracts.Discounts.ChargeDiscountTerms? DiscountTerms = null
);

public sealed record SeatsCheckoutResponse(
    Guid PaymentId,
    string CheckoutUrl,
    string ProviderSessionId,
    DateTime ExpiresAtUtc
);
