namespace TaxVision.PaymentApp.Domain.Audit;

/// <summary>Acción auditada sobre un aggregate de PaymentApp. Persistida como string
/// (HasConversion&lt;string&gt;) — el enum solo aporta type-safety en código, a diferencia del
/// <c>Action: string</c> libre que usa <c>SubscriptionAuditLog</c>.</summary>
public enum PaymentAuditAction
{
    SaaSPaymentCreated = 1,
    SaaSPaymentMarkedProcessing = 2,
    SaaSPaymentRequiresAction = 3,
    SaaSPaymentSucceeded = 4,
    SaaSPaymentFailed = 5,
    SaaSPaymentCancelled = 6,
    SaaSPaymentRefundedPartial = 7,
    SaaSPaymentRefundedFull = 8,
    SaaSPaymentChargedBack = 9,
    SaaSPaymentLegalHoldSet = 10,
    SaaSPaymentLegalHoldCleared = 11,
    ProviderCustomerRegistered = 12,
    PaymentMethodAttached = 13,
    PaymentMethodDetached = 14,
    PaymentMethodSetDefault = 15,

    // Invariante §4 del plan de rate limiting — categoría M exige rastro incluso al 429 (ver
    // PaymentAuditLogRateLimitAuditSink). Sin aggregate real (bloqueado antes de resolver el
    // SaaSPayment) — AggregateType="RateLimitPolicy", AggregateId=Guid.Empty.
    RateLimitBlocked = 16,
    OnboardingPaymentMethodAvailabilityChanged = 17,
    SaaSPaymentReviewRequired = 18,
    SaaSPaymentReviewResolved = 19,

    // El proveedor rechazó el reembolso: no se movió dinero.
    SaaSPaymentRefundRejected = 20,

    // Un operador de plataforma pidió reintentar el cobro.
    SaaSPaymentRetriedByOperator = 21,

    // Un operador cambió las credenciales de un proveedor de la plataforma (sin valores).
    PlatformProviderConfigured = 22,
}
