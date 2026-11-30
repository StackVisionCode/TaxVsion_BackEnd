using BuildingBlocks.Messaging.PaymentAppIntegrationEvents;
using TaxVision.PaymentApp.Domain.SaaSPayments;

namespace TaxVision.PaymentApp.Application.SaaSPayments.Common;

/// <summary>
/// Regla del dueño (PRC-03): todo lo que se cobra sale en el recibo con su nombre comercial y, si cubre un período,
/// con ciclo y período. Cada tipo de cobro declara en qué grupo va; un tipo nuevo sin declarar rompe la prueba de
/// arquitectura. Solo describe: el cobro nunca se frena por el detalle del recibo.
/// </summary>
public static class SaaSChargeReceiptPolicy
{
    public const string CommercialName = "commercial name";
    public const string BillingCycle = "billing cycle";
    public const string Period = "period";

    // Renuevan o cubren un período: nombre comercial, ciclo y período.
    private static readonly HashSet<SaaSPaymentType> Periodic =
    [
        SaaSPaymentType.SubscriptionRenewal,
        SaaSPaymentType.SubscriptionRenewalCheckout,
        SaaSPaymentType.SeatRenewal,
        SaaSPaymentType.AddOnRenewal,
        SaaSPaymentType.SeatsPurchaseCharge,
        SaaSPaymentType.AddOnPurchaseCharge,
        SaaSPaymentType.PlanChangeCharge,
        SaaSPaymentType.PlanChangeCheckout,
        SaaSPaymentType.OnboardingInitial,
    ];

    // Se compran una vez: solo nombre comercial.
    private static readonly HashSet<SaaSPaymentType> OneOff = [SaaSPaymentType.WalletTopUp];

    // No son una compra: no llevan recibo de compra.
    private static readonly HashSet<SaaSPaymentType> WithoutPurchaseReceipt =
    [
        SaaSPaymentType.Refund,
        SaaSPaymentType.ChargeBack,
    ];

    public static bool IsDeclared(SaaSPaymentType type) =>
        Periodic.Contains(type) || OneOff.Contains(type) || WithoutPurchaseReceipt.Contains(type);

    /// <summary>Lo que les falta a las líneas para cumplir la regla de su tipo de cobro; vacío si cumplen.</summary>
    public static IReadOnlyList<string> Gaps(SaaSPaymentType type, IReadOnlyList<SaaSChargeLine> lines)
    {
        if (WithoutPurchaseReceipt.Contains(type) || (lines.Count == 0 && OneOff.Contains(type)))
            return [];

        var gaps = new List<string>();
        if (lines.Count == 0 || lines.Any(line => string.IsNullOrWhiteSpace(line.Detail)))
            gaps.Add(CommercialName);
        if (!Periodic.Contains(type))
            return gaps;
        if (lines.Count == 0 || lines.Any(line => string.IsNullOrWhiteSpace(line.BillingCycle)))
            gaps.Add(BillingCycle);
        if (lines.Count == 0 || lines.Any(line => line.PeriodStartUtc is null || line.PeriodEndUtc is null))
            gaps.Add(Period);
        return gaps;
    }
}
