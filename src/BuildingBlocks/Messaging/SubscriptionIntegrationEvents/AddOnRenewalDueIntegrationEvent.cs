using Wolverine.Attributes;

namespace BuildingBlocks.Messaging.SubscriptionIntegrationEvents;

/// <summary>Intent publicado por Subscription cuando un add-on necesita cobrarse para
/// renovarse. Independiente de SubscriptionRenewalDue y de SeatRenewalDue.</summary>
[MessageIdentity("BuildingBlocks.Messaging.SubscriptionIntegrationEvents.AddOnRenewalDueIntegrationEvent")]
public sealed record AddOnRenewalDueIntegrationEvent : IntegrationEvent
{
    public required Guid TenantAddOnId { get; init; }
    public required string AddOnCode { get; init; }
    public required DateTime PeriodStartUtc { get; init; }
    public required DateTime PeriodEndUtc { get; init; }
    public required string IdempotencyKey { get; init; }

    /// <summary>Precio estampado en el add-on al momento de su contratación (fuente de
    /// verdad del pricing) — PaymentApp nunca calcula precios.</summary>
    public required long AmountCents { get; init; }
    public required string Currency { get; init; }

    /// <summary>Descuento vigente de la suscripción ya restado en AmountCents, y su fuente (Code | Admin).
    /// Null cuando el cobro no lleva descuento (y en eventos viejos).</summary>
    public long? DiscountAmountCents { get; init; }
    public string? DiscountSource { get; init; }
    public string? DiscountLabel { get; init; }

    /// <summary>El descuento como datos, para el recibo en el idioma de la oficina. Null sin descuento y en eventos viejos.</summary>
    public BuildingBlocks.Contracts.Discounts.ChargeDiscountTerms? DiscountTerms { get; init; }

    /// <summary>Para el recibo: nombre comercial, unidades y ciclo (Monthly | Yearly). Null en eventos viejos.</summary>
    public string? AddOnName { get; init; }

    /// <summary>PRC-07: nombre comercial en español del catálogo (opcional; null en mensajes viejos).</summary>
    public string? AddOnNameEs { get; init; }

    public int? Quantity { get; init; }
    public string? BillingCycle { get; init; }
}
