using BuildingBlocks.Messaging.PlatformIntegrationEvents;
using BuildingBlocks.Platform.OperatorAudit;
using BuildingBlocks.Results;
using Wolverine;

namespace TaxVision.PaymentApp.Application.Platform;

/// <summary>
/// V2-F2-L06: acciones de operador que PaymentApp registra en la auditoría de plataforma. Solo con el sello del comando (lo
/// pone la Api para un PlatformAdmin con la auditoría encendida). Se arma antes de guardar y se publica después.
/// </summary>
public static class PaymentAppOperatorAudit
{
    public const string SourceService = "PaymentApp";
    public const string PaymentMethodResource = "OnboardingPaymentMethod";
    public const string SaaSPaymentResource = "SaaSPayment";
    public const string WebhookEventResource = "WebhookEvent";
    public const string PlatformProviderResource = "PlatformPaymentProvider";
    public const string PaymentMethodAvailabilityChanged = "onboarding.payment_method_availability_changed";
    public const string OnboardingResultRepublished = "saas_payment.onboarding_result_republished";
    public const string RefundRecorded = "saas_payment.refund_recorded";
    public const string ReviewResolved = "saas_payment.review_resolved";
    public const string PaymentsExported = "saas_payment.exported";
    public const string ReceiptViewed = "saas_payment.receipt_viewed";
    public const string PaymentCancelled = "saas_payment.cancelled";
    public const string RetryRequested = "saas_payment.retry_requested";
    public const string LegalHoldChanged = "saas_payment.legal_hold_changed";
    public const string WebhookReprocessed = "webhook_event.reprocess_requested";
    public const string PlatformProviderConfigured = "platform_provider.configured";
    public const string PlatformProviderTested = "platform_provider.connection_tested";

    public static readonly Error InvalidTicketId = new(
        "Platform.TicketIdInvalid",
        "TicketId must be at most 64 letters, digits, '-', '_' or '#'."
    );

    public static Result<PlatformOperatorActionRecordedIntegrationEvent?> Build(
        PlatformOperatorStamp? stamp,
        string action,
        string resourceType,
        string resourceId,
        Guid? targetTenantId = null,
        object? after = null,
        string? reason = null,
        bool sensitiveRead = false,
        string? ticketId = null
    ) =>
        PlatformOperatorAudit.BuildFor(
            stamp,
            SourceService,
            new PlatformOperatorAction(action, resourceType, resourceId)
            {
                TargetTenantId = targetTenantId,
                After = after,
                Reason = ReasonOf(reason),
                IsSensitiveRead = sensitiveRead,
                TicketId = ticketId,
            }
        );

    /// <summary>Ticket opcional del operador: hasta 64 caracteres [A-Za-z0-9-_#].</summary>
    public static bool IsValidTicketId(string? ticketId) =>
        ticketId is null
        || ticketId.Trim() is { Length: > 0 and <= 64 } trimmed
            && trimmed.All(c => char.IsAsciiLetterOrDigit(c) || c is '-' or '_' or '#');

    /// <summary>Solo viaja el motivo que cumple <see cref="PlatformReason"/>; el completo queda en la auditoría propia.</summary>
    public static string? ReasonOf(string? reason) =>
        PlatformReason.Create(reason) is { IsSuccess: true } parsed ? parsed.Value.Value : null;

    public static async Task PublishAsync(IMessageBus bus, PlatformOperatorActionRecordedIntegrationEvent? record)
    {
        if (record is not null)
            await bus.PublishAsync(record);
    }
}
