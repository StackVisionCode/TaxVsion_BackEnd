namespace TaxVision.PaymentApp.Application.Admin.Queries;

/// <summary>Igual que <c>SaaSPaymentResponse</c> pero con <see cref="TenantId"/>. Sin el motivo de fallo crudo
/// del proveedor: la consola muestra el código (regla de PII de pago de F6).</summary>
public sealed record SaaSPaymentAdminResponse(
    Guid Id,
    Guid TenantId,
    string Status,
    string Type,
    long AmountCents,
    string Currency,
    string ProviderCode,
    string? ExternalChargeReference,
    string? FailureCode,
    DateTime? NextRetryAtUtc,
    DateTime? PaidAtUtc,
    DateTime CreatedAtUtc
);
