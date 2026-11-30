using TaxVision.PaymentApp.Application.Abstractions.Payments;
using TaxVision.PaymentApp.Domain.ValueObjects;

namespace TaxVision.PaymentApp.Application.PlanChangeCheckouts.Commands;

/// <summary>
/// Crea (o replay idempotente) la sesión de checkout hosteada para pagar un upgrade de plan, cuando el
/// tenant NO tiene método de pago en archivo. Subscription ya resolvió el precio COMPLETO del plan destino,
/// así que acá no se resuelve nada. <see cref="PlanChangeRequestId"/> viaja como <c>TargetAggregateId</c> del
/// pago: es la misma correlación que usa el cobro off-session, así que el resultado cierra el mismo request.
/// </summary>
public sealed record CreatePlanChangeCheckoutCommand(
    Guid TenantId,
    Guid PlanChangeRequestId,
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
    // Detalle del cobro (plan y extras) para el recibo, y cómo se ve en el historial. Opcionales.
    IReadOnlyList<BuildingBlocks.Messaging.PaymentAppIntegrationEvents.SaaSChargeLine>? Lines = null,
    string? ConceptDisplayName = null,
    // Descuento vigente de la suscripción que ya va restado en AmountCents, y su fuente (Code | Admin).
    long? DiscountAmountCents = null,
    string? DiscountSource = null,
    string? DiscountLabel = null,
    // El descuento como datos, para el recibo en el idioma de la oficina.
    BuildingBlocks.Contracts.Discounts.ChargeDiscountTerms? DiscountTerms = null
);

public sealed record PlanChangeCheckoutResponse(
    Guid PaymentId,
    string CheckoutUrl,
    string ProviderSessionId,
    DateTime ExpiresAtUtc
);
