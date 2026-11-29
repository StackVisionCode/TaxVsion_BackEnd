using Wolverine.Attributes;

namespace BuildingBlocks.Messaging.SubscriptionIntegrationEvents;

/// <summary>
/// Intent publicado por Subscription cuando la suscripción base de un tenant necesita
/// cobrarse para renovarse. Subscription no conoce al payment provider — PaymentApp
/// consume este evento y responde con SubscriptionRenewalPaymentSucceeded/FailedIntegrationEvent.
/// </summary>
[MessageIdentity("BuildingBlocks.Messaging.SubscriptionIntegrationEvents.SubscriptionRenewalDueIntegrationEvent")]
public sealed record SubscriptionRenewalDueIntegrationEvent : IntegrationEvent
{
    public required Guid TenantSubscriptionId { get; init; }
    public required string PlanCode { get; init; }
    public required DateTime PeriodStartUtc { get; init; }
    public required DateTime PeriodEndUtc { get; init; }
    public required string IdempotencyKey { get; init; }

    /// <summary>Precio del plan/ciclo resuelto por Subscription en el momento de publicar
    /// el intent (fuente de verdad del pricing) — PaymentApp nunca calcula precios. Ya neteado
    /// del descuento de referido si <see cref="CodeReservationId"/> viene poblado.</summary>
    public required long AmountCents { get; init; }
    public required string Currency { get; init; }

    /// <summary>Poblados solo cuando Subscription reservó el descuento de bienvenida del
    /// referido contra Growth antes de publicar este evento (ver ActivateSubscriptionHandler,
    /// Fase 4 Referidos). PaymentApp los guarda en el SaaSPayment y, si el cobro tiene éxito,
    /// además del evento tipado de siempre publica el evento genérico
    /// PaymentIntegrationEvents.PaymentSucceededIntegrationEvent con estos mismos datos, para
    /// que el consumidor de Growth (sin cambios) confirme la reserva.</summary>
    public Guid? CodeReservationId { get; init; }
    public Guid? CodeReservationPaymentId { get; init; }
    public long? DiscountAmountCents { get; init; }
    public string? PromotionSnapshotHash { get; init; }

    /// <summary>Fuente del descuento vigente de la suscripción (Code | Admin) cuando DiscountAmountCents lo es;
    /// null para el descuento de referido del alta y en eventos viejos.</summary>
    public string? DiscountSource { get; init; }
    public string? DiscountLabel { get; init; }

    /// <summary>El descuento como datos, para el recibo en el idioma de la oficina. Null sin descuento y en eventos viejos.</summary>
    public BuildingBlocks.Contracts.Discounts.ChargeDiscountTerms? DiscountTerms { get; init; }

    /// <summary>D-D: una línea por cosa cuando el plan renueva junto con asientos y add-ons. Null si va solo el plan.</summary>
    public IReadOnlyList<PaymentAppIntegrationEvents.SaaSChargeLine>? Lines { get; init; }
}
