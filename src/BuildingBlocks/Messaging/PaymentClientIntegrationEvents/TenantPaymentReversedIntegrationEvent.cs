using Wolverine.Attributes;

namespace BuildingBlocks.Messaging.PaymentClientIntegrationEvents;

/// <summary>
/// PW-13: un <c>TenantPayment</c> ya cobrado se devolvió (<c>Refund</c>) o se disputó (<c>Chargeback</c>) en el
/// proveedor de la oficina. Para <c>PurposeKind = InvoicePayment</c>, Billing descuenta lo devuelto de la factura.
/// <see cref="TotalReversedCents"/> es el acumulado devuelto del pago (no el delta): el consumidor es idempotente.
/// </summary>
[MessageIdentity("paymentclient.tenant_payment.reversed.v1")]
public sealed record TenantPaymentReversedIntegrationEvent : IntegrationEvent
{
    public required Guid TenantPaymentId { get; init; }
    public required string ProviderCode { get; init; }
    public required string PurposeKind { get; init; }
    public string? ExternalReferenceId { get; init; }

    /// <summary>Refund o Chargeback.</summary>
    public required string Kind { get; init; }
    public required long TotalReversedCents { get; init; }
    public required long PaymentAmountCents { get; init; }
    public required string Currency { get; init; }
    public required DateTime ReversedAtUtc { get; init; }
}
