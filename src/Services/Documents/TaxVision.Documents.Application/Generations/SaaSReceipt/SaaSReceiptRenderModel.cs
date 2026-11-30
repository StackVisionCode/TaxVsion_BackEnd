using System.Globalization;
using TaxVision.Documents.Application.Abstractions;
using TaxVision.Documents.Application.Generations.Receipts;

namespace TaxVision.Documents.Application.Generations.SaaSReceipt;

/// <summary>
/// Los datos que lee <c>saas.receipt.v1</c>, en el idioma del recibo (PRC-03): etiquetas, fechas y moneda en esa
/// cultura, y cada línea con su nombre comercial, ciclo, período y descuento. Un comando viejo sin idioma sale en inglés.
/// </summary>
public static class SaaSReceiptRenderModel
{
    public static IReadOnlyDictionary<string, object?> Build(
        SaaSReceiptPayload receipt,
        IssuerSnapshot issuer,
        string? brandLogoDataUri
    )
    {
        var language = SaaSReceiptText.LanguageOf(receipt.Language);
        var labels = SaaSReceiptText.Labels(language);
        // Subtotal bruto y filas de descuento junto al resto del recibo.
        var data = new Dictionary<string, object>(
            ReceiptRenderData.Totals(receipt.AmountPaidCents, receipt.DiscountRows((string)labels["discount"]))
        )
        {
            ["language"] = language,
            ["text"] = labels,
            ["officeName"] = receipt.OfficeName,
            ["description"] = receipt.Description,
            ["price"] = SaaSReceiptText.Money(receipt.AmountPaidCents, language),
            ["currency"] = receipt.Currency,
            ["paidAt"] = ReceiptRenderData.PaidAt(receipt.PaidAtUtc, receipt.TimeZoneId, language),
            ["transactionReferenceMask"] = receipt.TransactionReferenceMask,
            // Vacíos cuando el cobro no tiene unidades que contar; la plantilla cae a 1 × el total.
            ["quantity"] = receipt.Quantity?.ToString(CultureInfo.InvariantCulture) ?? string.Empty,
            ["unitPrice"] = receipt.UnitAmountCents is { } unit ? SaaSReceiptText.Money(unit, language) : string.Empty,
            // Un comando viejo no trae subtítulo: cae a "{emisor} subscription" en su idioma.
            ["secondaryDescription"] = string.IsNullOrWhiteSpace(receipt.SecondaryDescription)
                ? SaaSReceiptText.SubscriptionOf(issuer.Name, language)
                : receipt.SecondaryDescription,
            // Una fila por cosa cobrada; sin líneas la plantilla muestra la fila única.
            ["hasLines"] = receipt.Lines is { Count: > 0 },
            ["lines"] = Lines(receipt, language),
            ["issuer"] = ReceiptRenderData.Issuer(issuer, brandLogoDataUri),
            // Vacíos cuando la oficina no tiene perfil: la plantilla cae al nombre de la oficina.
            ["billedTo"] = new Dictionary<string, object>
            {
                ["legalName"] = receipt.BilledToLegalName?.Trim() ?? string.Empty,
                ["ein"] = receipt.BilledToEin?.Trim() ?? string.Empty,
                ["address"] = receipt.BilledToAddress?.Trim() ?? string.Empty,
            },
        };

        return new Dictionary<string, object?> { ["receipt"] = data };
    }

    private static List<Dictionary<string, object>> Lines(SaaSReceiptPayload receipt, string language) =>
        [
            .. (receipt.Lines ?? []).Select(line => new Dictionary<string, object>
            {
                ["description"] = SaaSReceiptLineText.Name(line, language),
                ["detail"] = SaaSReceiptLineText.Detail(line, language, receipt.TimeZoneId),
                ["discount"] = line.DiscountAmountCents is > 0
                    ? SaaSReceiptText.Money(line.DiscountAmountCents.Value, language)
                    : string.Empty,
                ["quantity"] = line.Quantity.ToString(CultureInfo.InvariantCulture),
                ["unitPrice"] = SaaSReceiptText.Money(line.UnitAmountCents, language),
                ["amount"] = SaaSReceiptText.Money(line.Quantity * line.UnitAmountCents, language),
            }),
        ];
}
