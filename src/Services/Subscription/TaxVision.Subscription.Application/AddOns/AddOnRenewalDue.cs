using BuildingBlocks.Messaging.SubscriptionIntegrationEvents;
using TaxVision.Subscription.Application.Common;
using TaxVision.Subscription.Domain.AddOns;

namespace TaxVision.Subscription.Application.AddOns;

/// <summary>El aviso de cobro de un add-on, de la compra directa o de su renovación. PRC-03: lleva el nombre comercial,
/// las unidades y el ciclo para el recibo; sin nombre va vacío, nunca el código.</summary>
public static class AddOnRenewalDue
{
    public static AddOnRenewalDueIntegrationEvent For(
        TenantAddOn addOn,
        string? addOnName,
        DateTime periodStartUtc,
        DateTime periodEndUtc,
        string idempotencyKey,
        DiscountedCharge charge,
        string correlationId,
        string? addOnNameEs = null
    ) =>
        new()
        {
            TenantId = addOn.TenantId,
            CorrelationId = correlationId,
            TenantAddOnId = addOn.Id,
            AddOnCode = addOn.AddOnCode,
            PeriodStartUtc = periodStartUtc,
            PeriodEndUtc = periodEndUtc,
            IdempotencyKey = idempotencyKey,
            AmountCents = charge.NetCents,
            Currency = addOn.UnitPrice.Currency,
            DiscountAmountCents = charge.DiscountCents,
            DiscountSource = charge.Source,
            DiscountLabel = charge.Label,
            DiscountTerms = charge.Terms,
            AddOnName = string.IsNullOrWhiteSpace(addOnName) ? null : addOnName.Trim(),
            AddOnNameEs = string.IsNullOrWhiteSpace(addOnNameEs) ? null : addOnNameEs.Trim(),
            Quantity = addOn.Quantity,
            BillingCycle = Subscriptions.Renewals.RenewalBundle.CycleName(addOn.BillingCycle),
        };
}
