using BuildingBlocks.Common;
using BuildingBlocks.Messaging.DocumentsIntegrationEvents;
using BuildingBlocks.Messaging.PaymentAppIntegrationEvents;
using BuildingBlocks.Results;
using Microsoft.Extensions.Logging;
using TaxVision.Documents.Application.Abstractions;
using Wolverine;

namespace TaxVision.Documents.Application.Generations.SaaSReceipt;

/// <summary>
/// Se confirmó un cobro SaaS: se genera su recibo. El concepto sale del tipo de pago, que es lo único que
/// PaymentApp sabe — Documents no le pregunta a nadie más, porque un recibo no debería depender de que otro
/// servicio esté arriba. El nombre de la oficina viaja en el evento, porque quien lo conoce es PaymentApp; el
/// idioma (PRC-03) y la zona salen de las proyecciones locales de la oficina.
/// </summary>
public static class SaaSPaymentSucceededReceiptConsumer
{
    public const string TemplateKey = "saas.receipt.v1";
    private const int TemplateVersion = 1;
    private const string SourceService = "payment-app";

    public static async Task Handle(
        SaaSPaymentSucceededIntegrationEvent evt,
        IMessageBus bus,
        ICorrelationContext correlation,
        ILogger<GenerateSaaSReceiptDocumentResult> logger,
        IOfficeTimeZone zones,
        IOfficeLanguageRefRepository languages,
        CancellationToken ct
    )
    {
        var correlationId = string.IsNullOrWhiteSpace(evt.CorrelationId)
            ? evt.EventId.ToString("N")
            : evt.CorrelationId;

        using (correlation.Push(correlationId))
        {
            if (evt.TenantId == Guid.Empty)
                return; // El pago de un onboarding tiene su propio recibo, pedido por Auth.

            // P7: el recibo va en la zona de la oficina que paga; PRC-03: y en su idioma (inglés si no se conoce).
            var officeZone = await zones.ResolveAsync(evt.TenantId, ct);
            var language = SaaSReceiptText.LanguageOf((await languages.GetAsync(evt.TenantId, ct))?.Language);
            var result = await bus.InvokeAsync<Result<GenerateSaaSReceiptDocumentResult>>(
                new GenerateSaaSReceiptDocumentCommand(
                    evt.TenantId,
                    evt.SaaSPaymentId,
                    TemplateKey,
                    TemplateVersion,
                    SourceService,
                    // Una clave por pago: la redelivery del evento no genera un segundo recibo.
                    IdempotencyKey: $"saas-receipt:{evt.SaaSPaymentId:N}",
                    correlationId,
                    ReceiptOf(evt, officeZone.Id, language)
                ),
                ct
            );

            if (result.IsFailure)
                logger.LogWarning(
                    "Could not request the receipt for payment {PaymentId}: {Code}.",
                    evt.SaaSPaymentId,
                    result.Error.Code
                );
        }
    }

    private static SaaSReceiptPayload ReceiptOf(
        SaaSPaymentSucceededIntegrationEvent evt,
        string timeZoneId,
        string language
    ) =>
        new(
            evt.OfficeName,
            SaaSReceiptText.Concept(evt.PaymentType, evt.Quantity ?? 0, evt.ConceptDisplayName, language),
            evt.AmountPaidCents,
            evt.Currency,
            evt.PaidAtUtc,
            evt.ProviderReferenceMask,
            evt.Quantity,
            evt.UnitAmountCents,
            SaaSReceiptText.Subtitle(evt.PaymentType, evt.Quantity ?? 0, language),
            evt.BilledTo?.LegalName,
            evt.BilledTo?.Ein,
            evt.BilledTo?.Address,
            evt.Lines,
            timeZoneId,
            evt.DiscountAmountCents,
            evt.DiscountLabel,
            language,
            evt.DiscountTerms
        );
}
