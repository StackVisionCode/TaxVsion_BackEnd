using TaxVision.PaymentApp.Application.SaaSPayments.Commands.ExecuteSaaSPaymentCharge;
using TaxVision.PaymentApp.Domain.SaaSPayments;
using TaxVision.PaymentApp.Domain.ValueObjects;

namespace TaxVision.PaymentApp.Application.SaaSPayments.Commands.ChargeSaaSPayment;

/// <summary>Orquesta un cobro completo: crea el <see cref="SaaSPayment"/>, despacha al
/// provider resuelto por <see cref="PaymentProviderCode"/>, y persiste el resultado.
/// Idempotente por <see cref="IdempotencyKey"/> — un segundo comando con la misma key
/// devuelve el pago ya existente sin volver a cobrar.</summary>
public sealed record ChargeSaaSPaymentCommand(
    Guid TenantId,
    string IdempotencyKey,
    long AmountCents,
    string Currency,
    SaaSPaymentType Type,
    Guid TargetAggregateId,
    PaymentProviderCode Provider,
    string PayerEmail,
    string? PayerName,
    Guid RequestedByUserId,
    /// <summary>Unidades y precio unitario del cobro, para el recibo. Opcionales: solo los llevan los
    /// cobros que tienen algo que contar, y PaymentApp los descarta si no cuadran con el importe.</summary>
    int? Quantity = null,
    long? UnitAmountCents = null,
    // Detalle cuando el cobro tiene varias cosas y cómo se ve en el historial; opcionales.
    IReadOnlyList<BuildingBlocks.Messaging.PaymentAppIntegrationEvents.SaaSChargeLine>? Lines = null,
    string? ConceptDisplayName = null,
    Guid? CodeReservationId = null,
    Guid? CodeReservationPaymentId = null,
    long? DiscountAmountCents = null,
    string? PromotionSnapshotHash = null,
    // Fuente del descuento vigente de la suscripción (Code | Admin); null si el cobro no lleva.
    string? DiscountSource = null,
    string? DiscountLabel = null,
    SaaSPaymentChargeStrategy Strategy = SaaSPaymentChargeStrategy.Authorize,
    // Id interno del método guardado (no la referencia del proveedor): no null = solo ese, o falla con MethodUnavailable.
    string? AuthorizedMethodId = null,
    // El descuento como datos, para el recibo en el idioma de la oficina.
    BuildingBlocks.Contracts.Discounts.ChargeDiscountTerms? DiscountTerms = null
);
