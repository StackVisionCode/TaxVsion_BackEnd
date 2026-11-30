using TaxVision.Documents.Application.Abstractions;
using TaxVision.Documents.Application.Generations.Receipts;
using TaxVision.Documents.Application.Generations.SaaSReceipt;

namespace TaxVision.Documents.Application.Generations.OnboardingReceipt;

/// <summary>
/// Los datos que lee <c>onboarding.receipt.v1</c> (Fluid solo resuelve claves sobre diccionarios). PRC-08: en el
/// idioma del registro en el landing, con el ciclo y el período del primer pago; sin idioma, inglés.
/// </summary>
public static class OnboardingReceiptRenderModel
{
    public static IReadOnlyDictionary<string, object?> Build(
        OnboardingReceiptPayload receipt,
        IssuerSnapshot issuer,
        string? brandLogoDataUri
    )
    {
        var language = SaaSReceiptText.LanguageOf(receipt.Language);
        var labels = OnboardingReceiptText.Labels(language);
        return new Dictionary<string, object?>
        {
            ["receipt"] = new Dictionary<string, object>(
                ReceiptRenderData.Totals(receipt.PricePaidCents, receipt.DiscountRows((string)labels["discount"]))
            )
            {
                ["language"] = language,
                ["text"] = labels,
                ["payerName"] = $"{receipt.PayerFirstName} {receipt.PayerLastName}".Trim(),
                ["payerEmail"] = receipt.PayerEmail,
                // "Billed to" = la oficina (a la atención del pagador) cuando se conoce su nombre.
                ["officeName"] = receipt.OfficeName?.Trim() ?? string.Empty,
                ["planName"] = receipt.PlanName,
                ["planLine"] = OnboardingReceiptText.PlanLine(receipt.PlanName, BrandOf(issuer), language),
                ["planDetail"] = OnboardingReceiptText.PlanDetail(receipt, language),
                ["price"] = SaaSReceiptText.Money(receipt.PricePaidCents, language),
                ["currency"] = receipt.Currency,
                ["paidAt"] = ReceiptRenderData.PaidAt(receipt.PaidAtUtc, receipt.TimeZoneId, language),
                ["transactionReferenceMask"] = receipt.TransactionReferenceMask,
                ["paymentMethodMasked"] = receipt.PaymentMethodMasked ?? string.Empty,
                ["issuer"] = ReceiptRenderData.Issuer(issuer, brandLogoDataUri),
            },
        };
    }

    // La frase del plan nombra la marca («TaxOffix»), no la razón social del emisor.
    private static string BrandOf(IssuerSnapshot issuer) =>
        string.IsNullOrWhiteSpace(issuer.BrandName) ? issuer.Name : issuer.BrandName.Trim();
}
