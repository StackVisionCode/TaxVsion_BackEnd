using BuildingBlocks.Messaging.PlatformIntegrationEvents;
using Microsoft.Extensions.Logging;
using TaxVision.PaymentApp.Application.Platform;
using TaxVision.PaymentApp.Domain.SaaSPayments;

namespace TaxVision.PaymentApp.Application.SaaSPayments.Commands.RefundSaaSPayment;

/// <summary>
/// V2-F2-L06: el desenlace del reembolso que pidió un operador, sin la referencia del proveedor. El proveedor ya
/// respondió: si el registro no se puede armar se anota en el log y el reembolso se guarda igual.
/// </summary>
internal static class RefundOperatorAudit
{
    public static PlatformOperatorActionRecordedIntegrationEvent? For(
        PlatformOperatorStamp? stamp,
        SaaSPayment payment,
        RefundRequest request,
        SaaSPaymentRefundRecordKind outcome,
        ILogger logger
    )
    {
        var built = PaymentAppOperatorAudit.Build(
            stamp,
            PaymentAppOperatorAudit.RefundRecorded,
            PaymentAppOperatorAudit.SaaSPaymentResource,
            payment.Id.ToString(),
            targetTenantId: payment.TenantId == Guid.Empty ? null : payment.TenantId,
            after: new
            {
                amountCents = request.Amount.AmountCents,
                currency = request.Amount.Currency,
                result = outcome.ToString(),
            },
            reason: request.Reason
        );
        if (built.IsSuccess)
            return built.Value;

        logger.LogWarning(
            "Operator audit for refund {RefundRequestId} was not built: {Error}.",
            request.Id,
            built.Error.Code
        );
        return null;
    }
}
