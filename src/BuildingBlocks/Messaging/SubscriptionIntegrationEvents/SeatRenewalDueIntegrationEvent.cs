using Wolverine.Attributes;

namespace BuildingBlocks.Messaging.SubscriptionIntegrationEvents;

/// <summary>Intent publicado por Subscription cuando un seat necesita cobrarse para
/// renovarse. Independiente de SubscriptionRenewalDue — un seat puede vencer sin que la
/// suscripción base venza, y viceversa.</summary>
[MessageIdentity("BuildingBlocks.Messaging.SubscriptionIntegrationEvents.SeatRenewalDueIntegrationEvent")]
public sealed record SeatRenewalDueIntegrationEvent : IntegrationEvent
{
    public required Guid SeatId { get; init; }
    public required DateTime PeriodStartUtc { get; init; }
    public required DateTime PeriodEndUtc { get; init; }
    public required string IdempotencyKey { get; init; }

    /// <summary>Precio estampado en el seat al momento de su compra (fuente de verdad del
    /// pricing) — PaymentApp nunca calcula precios.</summary>
    public required long AmountCents { get; init; }
    public required string Currency { get; init; }

    /// <summary>Descuento vigente de la suscripción ya restado en AmountCents, y su fuente (Code | Admin).
    /// Null cuando el cobro no lleva descuento (y en eventos viejos).</summary>
    public long? DiscountAmountCents { get; init; }
    public string? DiscountSource { get; init; }
    public string? DiscountLabel { get; init; }

    /// <summary>El descuento como datos, para el recibo en el idioma de la oficina. Null sin descuento y en eventos viejos.</summary>
    public BuildingBlocks.Contracts.Discounts.ChargeDiscountTerms? DiscountTerms { get; init; }

    /// <summary>Para el recibo (PRC-03): tipo de asiento (Standard, Portal…) y ciclo (Monthly | Yearly). Null en
    /// eventos viejos.</summary>
    public string? SeatType { get; init; }
    public string? BillingCycle { get; init; }
}
