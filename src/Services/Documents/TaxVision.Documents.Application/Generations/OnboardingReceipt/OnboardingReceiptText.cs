using BuildingBlocks.Messaging.PaymentAppIntegrationEvents;
using TaxVision.Documents.Application.Generations.SaaSReceipt;

namespace TaxVision.Documents.Application.Generations.OnboardingReceipt;

/// <summary>
/// PRC-08: textos del recibo del alta en inglés y español, en el idioma del registro en el landing (inglés si no
/// viaja). Reusa las etiquetas del recibo SaaS y cambia solo lo propio del alta.
/// </summary>
public static class OnboardingReceiptText
{
    public static Dictionary<string, object> Labels(string? language)
    {
        var labels = SaaSReceiptText.Labels(language);
        var spanish = SaaSReceiptText.IsSpanish(language);
        labels["proof"] = spanish
            ? "Este documento es tu comprobante oficial del pago de tu alta."
            : "This document is your official proof of payment for your onboarding.";
        labels["attn"] = spanish ? "A la atención de:" : "Attn:";
        labels["customer"] = spanish ? "Cliente nuevo" : "Onboarding customer";
        labels["paymentMethod"] = spanish ? "Método de pago" : "Payment method";
        return labels;
    }

    /// <summary>«Professional plan — TaxOffix subscription» / «Plan Professional — suscripción de TaxOffix».</summary>
    public static string PlanLine(string planName, string issuerName, string? language) =>
        SaaSReceiptText.IsSpanish(language)
            ? $"Plan {planName.Trim()} — suscripción de {issuerName}"
            : $"{planName.Trim()} plan — {issuerName} subscription";

    /// <summary>
    /// Ciclo y período del primer pago («Yearly · Nov 29, 2026 – Nov 29, 2027»), que empieza el día del pago. Sin
    /// ciclo (payload viejo), el subtítulo genérico del alta.
    /// </summary>
    public static string PlanDetail(OnboardingReceiptPayload receipt, string? language)
    {
        var endUtc = receipt.BillingCycle?.Trim().ToLowerInvariant() switch
        {
            "monthly" => receipt.PaidAtUtc.AddMonths(1),
            "yearly" or "annual" => receipt.PaidAtUtc.AddYears(1),
            _ => (DateTime?)null,
        };
        if (endUtc is null)
            return SaaSReceiptText.IsSpanish(language)
                ? "Activación de la oficina · acceso completo a la plataforma"
                : "Office activation · full platform access";

        var line = new SaaSChargeLine(
            receipt.PlanName,
            1,
            receipt.PricePaidCents,
            "Plan",
            PeriodStartUtc: receipt.PaidAtUtc,
            PeriodEndUtc: endUtc,
            BillingCycle: receipt.BillingCycle
        );
        return SaaSReceiptLineText.Detail(line, language, receipt.TimeZoneId);
    }
}
