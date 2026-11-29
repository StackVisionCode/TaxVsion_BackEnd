using BuildingBlocks.Results;

namespace TaxVision.Auth.Onboarding.Application.Abstractions;

/// <summary>PayFlow (Fase 11) — Auth calling Documents' M2M endpoint to request the onboarding
/// receipt PDF (Fase 10). Fire-and-forget: the caller does not wait for the file, it arrives later
/// via <c>DocumentGenerationCompletedIntegrationEvent</c> (see
/// OnboardingReceiptGenerationCompletedConsumer). Same in-process JWT minting pattern as
/// <see cref="IPaymentAppOnboardingClient"/> — see <c>ReceiptDocumentClient</c> for why.</summary>
public interface IReceiptDocumentClient
{
    Task<Result> RequestReceiptGenerationAsync(RequestReceiptGenerationRequest request, CancellationToken ct = default);
}

/// <summary>Datos del recibo tal cual los conoce Auth al momento del pago. Los montos viajan en
/// centavos + moneda (mismo shape que OnboardingPaymentSucceededIntegrationEvent) —
/// TransactionReferenceMask son los últimos 4 caracteres de la referencia de pago del proveedor,
/// nunca la referencia completa. OfficeName (opcional) = nombre de la oficina escrito en el registro; el
/// recibo lo muestra en "Billed to" cuando ya se conoce.</summary>
public sealed record RequestReceiptGenerationRequest(
    Guid OnboardingId,
    string PayerFirstName,
    string PayerLastName,
    string PayerEmail,
    string PlanName,
    long PricePaidCents,
    string Currency,
    DateTime PaidAtUtc,
    string TransactionReferenceMask,
    string? PaymentMethodMasked,
    string IdempotencyKey,
    string CorrelationId,
    string? OfficeName = null,
    string? TimeZoneId = null,
    // Precio de lista y cada descuento, para que el recibo los detalle. Null sin códigos.
    long? GrossAmountCents = null,
    IReadOnlyList<TaxVision.Auth.Onboarding.Domain.TenantOnboardings.OnboardingReceiptDiscount>? Discounts = null,
    // PRC-08: ciclo del alta e idioma del registro; sin idioma, Documents escribe en inglés.
    string? BillingCycle = null,
    string? Language = null
);
