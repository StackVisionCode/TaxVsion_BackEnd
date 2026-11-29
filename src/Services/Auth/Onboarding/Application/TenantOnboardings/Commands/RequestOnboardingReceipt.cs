using Microsoft.Extensions.Logging;
using TaxVision.Auth.Onboarding.Application.Abstractions;

namespace TaxVision.Auth.Onboarding.Application.TenantOnboardings.Commands;

/// <summary>
/// Comando local (Wolverine) que le pide a Documents generar el PDF del RECIBO de pago del comprador —
/// cortesía al pagador, distinto de la factura financiera que asienta Billing. Auto-contenido: lleva los
/// datos del pago tomados del onboarding EN MEMORIA por el caller (mismo motivo que
/// <see cref="OnboardingFinalizeCommand"/>). El PDF llega después, asíncrono, vía
/// <c>DocumentGenerationCompletedIntegrationEvent</c> (lo cierra OnboardingReceiptGenerationCompletedConsumer).
/// Idempotente en Documents por <c>Idempotency-Key</c>: un reintento no duplica el recibo.
/// </summary>
public sealed record RequestOnboardingReceiptCommand(
    Guid OnboardingId,
    string PayerFirstName,
    string PayerLastName,
    string PayerEmail,
    string PlanName,
    long PricePaidCents,
    string Currency,
    DateTime PaidAtUtc,
    // Referencia cruda del proveedor de pago; el handler la enmascara (últimos 4). Null en el carril $0.
    string? ProviderPaymentReference,
    string? PaymentMethodMasked,
    string CorrelationId,
    // Nombre de la oficina del registro. El recibo del pago se pide antes del registro (null); un
    // reenvío posterior ya lo conoce.
    string? OfficeName = null,
    string? TimeZoneId = null,
    // Precio de lista y cada descuento del alta (filas del recibo). Null sin códigos.
    long? GrossAmountCents = null,
    IReadOnlyList<TaxVision.Auth.Onboarding.Domain.TenantOnboardings.OnboardingReceiptDiscount>? Discounts = null,
    // PRC-08: ciclo del alta (el recibo muestra el período) e idioma del registro en el landing.
    string? BillingCycle = null,
    string? Language = null
);

public static class RequestOnboardingReceiptHandler
{
    public static async Task Handle(
        RequestOnboardingReceiptCommand command,
        IReceiptDocumentClient receipts,
        ILogger<RequestOnboardingReceiptCommand> logger,
        CancellationToken ct
    )
    {
        // Últimos 4 caracteres de la referencia del proveedor (nunca la referencia completa); vacío en $0.
        var reference = command.ProviderPaymentReference ?? string.Empty;
        var mask = reference.Length <= 4 ? reference : reference[^4..];

        var result = await receipts.RequestReceiptGenerationAsync(
            new RequestReceiptGenerationRequest(
                command.OnboardingId,
                command.PayerFirstName,
                command.PayerLastName,
                command.PayerEmail,
                command.PlanName,
                command.PricePaidCents,
                command.Currency,
                command.PaidAtUtc,
                mask,
                command.PaymentMethodMasked,
                IdempotencyKey: $"onb-receipt:{command.OnboardingId:N}",
                command.CorrelationId,
                command.OfficeName,
                command.TimeZoneId,
                command.GrossAmountCents,
                command.Discounts,
                command.BillingCycle,
                command.Language
            ),
            ct
        );

        // Fallo transitorio (Documents caído) → lanza para que Wolverine reintente; la generación
        // deduplica por Idempotency-Key, así que reintentar no produce un segundo recibo.
        if (result.IsFailure)
            throw new InvalidOperationException(
                $"Onboarding receipt request failed for {command.OnboardingId}: {result.Error.Code} - {result.Error.Message}"
            );

        logger.LogInformation(
            "Onboarding {OnboardingId} receipt generation requested to Documents.",
            command.OnboardingId
        );
    }
}
