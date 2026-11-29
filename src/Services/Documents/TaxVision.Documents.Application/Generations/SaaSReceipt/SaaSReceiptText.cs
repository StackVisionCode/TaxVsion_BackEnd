using System.Globalization;
using BuildingBlocks.Contracts.Discounts;
using TaxVision.Documents.Domain.Offices;

namespace TaxVision.Documents.Application.Generations.SaaSReceipt;

/// <summary>
/// Textos del recibo SaaS en inglés y español (PRC-03): etiquetas de la plantilla, concepto y subtítulo por tipo de
/// cobro. El idioma sale de la oficina; sin dato, inglés. La moneda usa en-US / es-US, como el CRM.
/// </summary>
public static class SaaSReceiptText
{
    private static readonly CultureInfo EnglishCulture = CultureInfo.GetCultureInfo("en-US");
    private static readonly CultureInfo SpanishCulture = CultureInfo.GetCultureInfo("es-US");

    public static string LanguageOf(string? language) => OfficeLanguageRef.Normalize(language);

    public static bool IsSpanish(string? language) => LanguageOf(language) == OfficeLanguageRef.Spanish;

    public static CultureInfo CultureOf(string? language) => IsSpanish(language) ? SpanishCulture : EnglishCulture;

    public static string Money(long amountCents, string? language) =>
        (amountCents / 100m).ToString("N2", CultureOf(language));

    /// <summary>Las etiquetas fijas de <c>saas.receipt.v1</c>.</summary>
    public static Dictionary<string, object> Labels(string? language) =>
        IsSpanish(language)
            ? new()
            {
                ["title"] = "Recibo de pago",
                ["kicker"] = "Recibo de pago",
                ["paid"] = "PAGADO",
                ["ref"] = "Ref.",
                ["date"] = "Fecha",
                ["confirmed"] = "Pago confirmado",
                ["proof"] = "Este documento es tu comprobante oficial de pago.",
                ["billedTo"] = "Facturado a",
                ["dba"] = "Nombre comercial:",
                ["ein"] = "EIN",
                ["office"] = "Oficina",
                ["issuedBy"] = "Emitido por",
                ["description"] = "Descripción",
                ["qty"] = "Cant.",
                ["unitPrice"] = "Precio unitario",
                ["amount"] = "Importe",
                ["subtotal"] = "Subtotal",
                ["discount"] = "Descuento",
                ["totalPaid"] = "Total pagado",
                ["paymentDetails"] = "Detalles del pago",
                ["paymentDate"] = "Fecha de pago",
                ["transactionReference"] = "Referencia de la transacción",
                ["status"] = "Estado",
                ["statusConfirmed"] = "Confirmado",
                ["legal"] =
                    "emite este recibo por un pago ya confirmado. No necesitas hacer nada más. Conserva este documento para tus registros.",
                ["questions"] = "¿Dudas? Escríbenos a",
                ["transactionRef"] = "Ref. de la transacción",
            }
            : new()
            {
                ["title"] = "Payment receipt",
                ["kicker"] = "Payment receipt",
                ["paid"] = "PAID",
                ["ref"] = "Ref.",
                ["date"] = "Date",
                ["confirmed"] = "Payment confirmed",
                ["proof"] = "This document is your official proof of payment.",
                ["billedTo"] = "Billed to",
                ["dba"] = "DBA",
                ["ein"] = "EIN",
                ["office"] = "Office",
                ["issuedBy"] = "Issued by",
                ["description"] = "Description",
                ["qty"] = "Qty",
                ["unitPrice"] = "Unit price",
                ["amount"] = "Amount",
                ["subtotal"] = "Subtotal",
                ["discount"] = "Discount",
                ["totalPaid"] = "Total paid",
                ["paymentDetails"] = "Payment details",
                ["paymentDate"] = "Payment date",
                ["transactionReference"] = "Transaction reference",
                ["status"] = "Status",
                ["statusConfirmed"] = "Confirmed",
                ["legal"] =
                    "issues this receipt for a payment that has already been confirmed. No further action is required. Please keep this document for your records.",
                ["questions"] = "Questions?",
                ["transactionRef"] = "Transaction ref.",
            };

    /// <summary>
    /// El concepto del cobro. En inglés manda el nombre que trae el pago; en español solo si es un nombre comercial
    /// (un add-on con nombre). Un tipo desconocido cae a una etiqueta genérica, nunca al nombre interno del tipo.
    /// </summary>
    public static string Concept(string paymentType, int quantity, string? conceptDisplayName, string? language)
    {
        var shown = string.IsNullOrWhiteSpace(conceptDisplayName) ? null : conceptDisplayName.Trim();
        if (!IsSpanish(language))
            return shown ?? EnglishConcept(paymentType, quantity);

        if (paymentType is "AddOnPurchaseCharge" or "AddOnRenewal" && shown is not null && !IsGenericAddOn(shown))
            return shown;
        if (paymentType is "PlanChangeCharge" or "PlanChangeCheckout" && shown is not null)
        {
            if (shown.Equals("Switch to yearly billing", StringComparison.OrdinalIgnoreCase))
                return "Cambio a facturación anual";
            if (shown.Equals("Switch to monthly billing", StringComparison.OrdinalIgnoreCase))
                return "Cambio a facturación mensual";
        }

        return SpanishConcept(paymentType, quantity);
    }

    /// <summary>Subtítulo de la fila única según el tipo de cobro (RECEIPT-GAP-09).</summary>
    public static string Subtitle(string paymentType, int quantity, string? language) =>
        IsSpanish(language) ? SpanishSubtitle(paymentType, quantity) : EnglishSubtitle(paymentType, quantity);

    /// <summary>Subtítulo de un comando viejo, que no trae el tipo de cobro.</summary>
    public static string SubscriptionOf(string issuerName, string? language) =>
        IsSpanish(language) ? $"Suscripción de {issuerName}" : $"{issuerName} subscription";

    /// <summary>
    /// La fila del descuento armada con sus datos, en el idioma del recibo («Promo code SPRI…0420 · 20% off» /
    /// «Código promocional SPRI…0420 · 20 % de descuento»). El código ya viene enmascarado.
    /// </summary>
    public static string DiscountLabel(ChargeDiscountTerms terms, string? language)
    {
        var spanish = IsSpanish(language);
        var code = string.IsNullOrWhiteSpace(terms.CodeDisplay) ? null : terms.CodeDisplay.Trim();
        var benefit = Benefit(terms, CultureOf(language), spanish);
        return terms.Kind switch
        {
            ChargeDiscountTerms.Referral => spanish ? "Descuento por referido" : "Referral discount",
            ChargeDiscountTerms.GiftCard => Join(spanish ? "Tarjeta de regalo" : "Gift card", code),
            ChargeDiscountTerms.PromoCode => WithBenefit(
                Join(spanish ? "Código promocional" : "Promo code", code),
                benefit,
                spanish
            ),
            _ when spanish => benefit is null ? "Descuento"
            : terms.PercentBasisPoints is null ? $"Descuento de {benefit}"
            : $"Descuento del {benefit}",
            _ => WithBenefit("Discount", benefit, spanish),
        };
    }

    private static string Join(string name, string? code) => code is null ? name : $"{name} {code}";

    private static string WithBenefit(string name, string? benefit, bool spanish) =>
        benefit is null ? name
        : spanish ? $"{name} · {benefit} de descuento"
        : $"{name} · {benefit} off";

    // «20%» / «20 %» o el monto («$5.00», «5.00 EUR»); null sin porcentaje ni monto.
    private static string? Benefit(ChargeDiscountTerms terms, CultureInfo culture, bool spanish)
    {
        if (terms.PercentBasisPoints is { } basisPoints)
        {
            var percent = (basisPoints / 100m).ToString("0.##", culture);
            return spanish ? $"{percent} %" : $"{percent}%";
        }
        if (terms.AmountCents is not { } cents)
            return null;
        var amount = (cents / 100m).ToString("N2", culture);
        return string.Equals(terms.Currency, "USD", StringComparison.OrdinalIgnoreCase) || terms.Currency is null
            ? $"${amount}"
            : $"{amount} {terms.Currency.ToUpperInvariant()}";
    }

    private static bool IsGenericAddOn(string name) => name.StartsWith("Add-on", StringComparison.OrdinalIgnoreCase);

    private static string EnglishConcept(string paymentType, int quantity) =>
        paymentType switch
        {
            // El primer cobro tiene además el recibo del onboarding; este es el que ofrece el historial del Account.
            "OnboardingInitial" => "First payment",
            "SubscriptionRenewal" or "SubscriptionRenewalCheckout" => "Subscription renewal",
            "SeatRenewal" => quantity > 1 ? $"{quantity} seat renewals" : "Seat renewal",
            "SeatsPurchaseCharge" => quantity switch
            {
                1 => "+1 seat",
                > 1 => $"+{quantity} seats",
                _ => "Extra seats",
            },
            "AddOnRenewal" => "Add-on renewal",
            "AddOnPurchaseCharge" => quantity > 1 ? $"Add-on × {quantity}" : "Add-on",
            "PlanChangeCharge" or "PlanChangeCheckout" => "Plan upgrade",
            "WalletTopUp" => "Wallet top-up",
            _ => "Subscription charge",
        };

    private static string SpanishConcept(string paymentType, int quantity) =>
        paymentType switch
        {
            "OnboardingInitial" => "Primer pago",
            "SubscriptionRenewal" or "SubscriptionRenewalCheckout" => "Renovación de la suscripción",
            "SeatRenewal" => quantity > 1 ? $"{quantity} renovaciones de asiento" : "Renovación de asiento",
            "SeatsPurchaseCharge" => quantity switch
            {
                1 => "+1 asiento",
                > 1 => $"+{quantity} asientos",
                _ => "Asientos adicionales",
            },
            "AddOnRenewal" => "Renovación de complemento",
            "AddOnPurchaseCharge" => quantity > 1 ? $"Complemento × {quantity}" : "Complemento",
            "PlanChangeCharge" or "PlanChangeCheckout" => "Mejora de plan",
            "WalletTopUp" => "Recarga del monedero",
            _ => "Cargo de la suscripción",
        };

    private static string EnglishSubtitle(string paymentType, int quantity) =>
        paymentType switch
        {
            "OnboardingInitial" => "First payment of your subscription",
            "SubscriptionRenewal" or "SubscriptionRenewalCheckout" => "Recurring charge for your plan",
            "SeatRenewal" => "Seat renewal for your subscription",
            "SeatsPurchaseCharge" => quantity switch
            {
                1 => "1 additional seat for your subscription",
                > 1 => $"{quantity} additional seats for your subscription",
                _ => "Additional seats for your subscription",
            },
            "AddOnRenewal" => "Add-on renewal for your subscription",
            "AddOnPurchaseCharge" => "Add-on for your subscription",
            "PlanChangeCharge" or "PlanChangeCheckout" => "Plan upgrade charge",
            "WalletTopUp" => "Prepaid wallet credit",
            _ => "Charge to your account",
        };

    private static string SpanishSubtitle(string paymentType, int quantity) =>
        paymentType switch
        {
            "OnboardingInitial" => "Primer pago de tu suscripción",
            "SubscriptionRenewal" or "SubscriptionRenewalCheckout" => "Cargo recurrente de tu plan",
            "SeatRenewal" => "Renovación de asientos de tu suscripción",
            "SeatsPurchaseCharge" => quantity switch
            {
                1 => "1 asiento adicional para tu suscripción",
                > 1 => $"{quantity} asientos adicionales para tu suscripción",
                _ => "Asientos adicionales para tu suscripción",
            },
            "AddOnRenewal" => "Renovación de un complemento de tu suscripción",
            "AddOnPurchaseCharge" => "Complemento para tu suscripción",
            "PlanChangeCharge" or "PlanChangeCheckout" => "Cargo por mejora de plan",
            "WalletTopUp" => "Saldo prepago del monedero",
            _ => "Cargo a tu cuenta",
        };
}
