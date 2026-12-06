using BuildingBlocks.Messaging.PlatformIntegrationEvents;
using BuildingBlocks.Platform.OperatorAudit;
using BuildingBlocks.Results;
using Wolverine;

namespace TaxVision.PaymentClient.Application.Platform;

/// <summary>
/// V2-F2-L06: acciones de operador que PaymentClient registra en la auditoría de plataforma. Solo con el sello del comando (lo
/// pone la Api para un PlatformAdmin con la auditoría encendida). Se arma antes de guardar y se publica después.
/// </summary>
public static class PaymentClientOperatorAudit
{
    public const string SourceService = "PaymentClient";
    public const string TenantPaymentResource = "TenantPayment";
    public const string SucceededSignalRepublished = "tenant_payment.succeeded_signal_republished";
    public const string PaymentsViewed = "tenant_payment.viewed";
    public const string PaymentsExported = "tenant_payment.exported";

    public static Result<PlatformOperatorActionRecordedIntegrationEvent?> Build(
        PlatformOperatorStamp? stamp,
        string action,
        string resourceType,
        string resourceId,
        Guid? targetTenantId = null,
        object? after = null,
        string? reason = null,
        bool sensitiveRead = false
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
            }
        );

    /// <summary>Solo viaja el motivo que cumple <see cref="PlatformReason"/>; el completo queda en la auditoría propia.</summary>
    public static string? ReasonOf(string? reason) =>
        PlatformReason.Create(reason) is { IsSuccess: true } parsed ? parsed.Value.Value : null;

    public static async Task PublishAsync(IMessageBus bus, PlatformOperatorActionRecordedIntegrationEvent? record)
    {
        if (record is not null)
            await bus.PublishAsync(record);
    }
}
