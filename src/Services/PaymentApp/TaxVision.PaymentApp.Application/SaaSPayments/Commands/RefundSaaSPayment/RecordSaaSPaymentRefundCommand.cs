using BuildingBlocks.Messaging.PlatformIntegrationEvents;

namespace TaxVision.PaymentApp.Application.SaaSPayments.Commands.RefundSaaSPayment;

/// <summary>
/// Paso 3 del reembolso (BB-8): registra lo que respondió el proveedor en otra transacción.
/// <list type="bullet">
/// <item>Sin <paramref name="RejectionCode"/>: el proveedor reembolsó. Si el dominio no lo acepta, la intención queda en
/// conciliación (no se reenvía) y el pago, en revisión.</item>
/// <item><paramref name="Unrecorded"/>: no se sabe si reembolsó y no se puede repetir. Va a conciliación.</item>
/// <item>Con <paramref name="RejectionCode"/>: rechazo definitivo, sin dinero movido. Se audita y, si
/// <paramref name="FlagRejectionForReview"/>, el pago entra a la bandeja.</item>
/// </list>
/// Con <paramref name="Operator"/> el resultado queda en la auditoría de plataforma (V2-F2-L06).
/// </summary>
public sealed record RecordSaaSPaymentRefundCommand(
    Guid SaaSPaymentId,
    Guid RequestId,
    string? ProviderRefundReference,
    string? RejectionCode = null,
    bool FlagRejectionForReview = false,
    bool Unrecorded = false,
    PlatformOperatorStamp? Operator = null
);

public enum SaaSPaymentRefundRecordKind
{
    Recorded = 1,
    Rejected = 2,
    NeedsReconciliation = 3,
}

/// <param name="VisibleForReview">El pago está en la bandeja de revisión sin resolver. False con un rechazo o una
/// conciliación pendiente quiere decir que nadie lo va a ver allí.</param>
public sealed record SaaSPaymentRefundRecord(SaaSPaymentRefundRecordKind Kind, bool VisibleForReview);
