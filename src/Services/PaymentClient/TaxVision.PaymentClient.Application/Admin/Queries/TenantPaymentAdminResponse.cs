namespace TaxVision.PaymentClient.Application.Admin.Queries;

/// <summary>Cobro de una oficina a su cliente, visto desde la plataforma. Sin identificadores ni referencias del
/// cliente (TaxpayerId, referencias externas) ni el motivo de fallo crudo: regla de PII de pago de F6.</summary>
public sealed record TenantPaymentAdminResponse(
    Guid Id,
    Guid TenantId,
    long AmountCents,
    string Currency,
    string PurposeKind,
    string ProviderCode,
    string Status,
    string? FailureCode,
    DateTime? PaidAtUtc,
    DateTime CreatedAtUtc
);
