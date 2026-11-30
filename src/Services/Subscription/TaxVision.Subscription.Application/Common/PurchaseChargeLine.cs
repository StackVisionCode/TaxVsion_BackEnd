using BuildingBlocks.Messaging.PaymentAppIntegrationEvents;
using TaxVision.Subscription.Application.Subscriptions.Renewals;
using TaxVision.Subscription.Domain.ValueObjects;

namespace TaxVision.Subscription.Application.Common;

/// <summary>
/// PRC-03: la línea del recibo de una compra que cubre desde hoy hasta el fin del período (el prorrateo). Va a precio
/// bruto, con su parte del descuento; si el bruto no se reparte exacto entre las unidades, va como una sola.
/// </summary>
public static class PurchaseChargeLine
{
    public static SaaSChargeLine For(
        string targetKind,
        string description,
        string detail,
        int quantity,
        long grossCents,
        long? discountCents,
        BillingCycle cycle,
        DateTime startUtc,
        DateTime endUtc,
        string? detailEs = null
    )
    {
        var exact = quantity > 1 && grossCents % quantity == 0;
        return new SaaSChargeLine(
            description,
            exact ? quantity : 1,
            exact ? grossCents / quantity : grossCents,
            targetKind,
            null,
            startUtc,
            endUtc,
            RenewalBundle.CycleName(cycle),
            detail,
            discountCents is > 0 ? discountCents : null,
            string.IsNullOrWhiteSpace(detailEs) ? null : detailEs.Trim()
        );
    }
}
