using BuildingBlocks.Domain;

namespace TaxVision.PaymentClient.Domain.TenantPayments.Events;

/// <summary>
/// PW-13: el proveedor devolvió (<c>Refund</c>) o disputó (<c>Chargeback</c>) un pago ya cobrado.
/// <see cref="TotalReversedCents"/> es el acumulado devuelto del pago, no el delta: aplicarlo dos veces no suma.
/// </summary>
public sealed record TenantPaymentReversedDomainEvent(
    Guid TenantId,
    Guid TenantPaymentId,
    string Kind,
    long TotalReversedCents,
    DateTime ReversedAtUtc
) : IDomainEvent
{
    public const string RefundKind = "Refund";
    public const string ChargebackKind = "Chargeback";
}
