namespace TaxVision.Documents.Application.Generations.SaaSReceipt;

/// <summary>
/// Datos del recibo de una compra SaaS de un tenant que YA existe. A diferencia del recibo de onboarding,
/// acá sí hay oficina a quién facturarle, y el concepto no es un plan sino lo que se cobró (renovación,
/// asientos, complemento, mejora de plan…).
/// </summary>
public sealed record SaaSReceiptPayload(
    string OfficeName,
    string Description,
    long AmountPaidCents,
    string Currency,
    DateTime PaidAtUtc,
    string TransactionReferenceMask,
    /// <summary>Unidades y precio unitario. Cuando faltan, el recibo muestra solo el concepto y el total.</summary>
    int? Quantity = null,
    long? UnitAmountCents = null,
    /// <summary>Línea secundaria debajo del concepto (p.ej. "Additional seats for your subscription",
    /// "Prepaid wallet credit"). Cuando viene vacía, la plantilla cae a "{issuer.name} subscription"
    /// — el comportamiento legacy, válido para renovaciones y planes.</summary>
    string? SecondaryDescription = null,
    /// <summary>"Billed to" del perfil de la oficina. Opcionales al final: un comando durable viejo, sin
    /// estos campos, sigue deserializando y el recibo muestra solo <see cref="OfficeName"/>.</summary>
    string? BilledToLegalName = null,
    string? BilledToEin = null,
    string? BilledToAddress = null,
    /// <summary>Una fila por cosa cobrada cuando el cobro tiene varias (p. ej. pasar a anual). Opcional al final por
    /// la misma razón que "Billed to"; sin líneas, el recibo muestra la fila única de siempre.</summary>
    IReadOnlyList<BuildingBlocks.Messaging.PaymentAppIntegrationEvents.SaaSChargeLine>? Lines = null,
    /// <summary>Zona de la oficina que paga (P7). Opcional al final: un comando viejo sale en UTC rotulado.</summary>
    string? TimeZoneId = null,
    /// <summary>Descuento del cobro (ya restado de lo pagado) y su etiqueta. Opcionales al final por los comandos viejos.</summary>
    long? DiscountAmountCents = null,
    string? DiscountLabel = null,
    /// <summary>Idioma de la oficina (en | es) para el recibo (PRC-03). Opcional al final: un comando viejo sale en inglés.</summary>
    string? Language = null,
    /// <summary>El descuento como datos para armar su frase en el idioma del recibo. Null en comandos viejos.</summary>
    BuildingBlocks.Contracts.Discounts.ChargeDiscountTerms? DiscountTerms = null
)
{
    /// <summary>La fila de descuento del recibo. Las líneas de cobros viejos ya suman lo pagado: ahí no se resta otra vez.
    /// Con datos, la frase sale en el idioma del recibo; sin ellos, la etiqueta que llegó.</summary>
    public IReadOnlyList<Receipts.ReceiptDiscount> DiscountRows(string fallbackLabel = "Discount")
    {
        if (DiscountAmountCents is not > 0)
            return [];
        if (Lines is { Count: > 0 } && Lines.Sum(line => line.Quantity * line.UnitAmountCents) == AmountPaidCents)
            return [];
        var label =
            DiscountTerms is { } terms ? SaaSReceiptText.DiscountLabel(terms, Language)
            : string.IsNullOrWhiteSpace(DiscountLabel) ? fallbackLabel
            : DiscountLabel.Trim();
        return [new Receipts.ReceiptDiscount(label, DiscountAmountCents.Value, DiscountTerms)];
    }
}

/// <summary>Registra la generación del recibo de una compra SaaS. Responde 202: el PDF se produce después.</summary>
public sealed record GenerateSaaSReceiptDocumentCommand(
    Guid TenantId,
    Guid SaaSPaymentId,
    string TemplateKey,
    int TemplateVersion,
    string SourceService,
    string IdempotencyKey,
    string CorrelationId,
    SaaSReceiptPayload Receipt
);

public sealed record GenerateSaaSReceiptDocumentResult(Guid GenerationId, string Status);

/// <summary>Comando local (cola durable) que genera el PDF. Transporta los datos, no los bytes.</summary>
public sealed record ProcessSaaSReceiptGenerationCommand(
    Guid GenerationId,
    Guid TenantId,
    Guid SaaSPaymentId,
    string TemplateKey,
    int TemplateVersion,
    string FileName,
    string CorrelationId,
    SaaSReceiptPayload Receipt
);
