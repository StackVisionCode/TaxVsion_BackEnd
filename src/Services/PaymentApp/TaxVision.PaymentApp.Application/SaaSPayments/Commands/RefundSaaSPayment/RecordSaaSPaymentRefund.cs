using BuildingBlocks.Common;
using BuildingBlocks.Persistence;
using BuildingBlocks.Results;
using Microsoft.Extensions.Logging;
using TaxVision.PaymentApp.Application.Abstractions;
using TaxVision.PaymentApp.Application.Common;
using TaxVision.PaymentApp.Application.Platform;
using TaxVision.PaymentApp.Domain.Audit;
using TaxVision.PaymentApp.Domain.SaaSPayments;
using Wolverine;

namespace TaxVision.PaymentApp.Application.SaaSPayments.Commands.RefundSaaSPayment;

public static class RecordSaaSPaymentRefundHandler
{
    public static async Task<Result<SaaSPaymentRefundRecord>> Handle(
        RecordSaaSPaymentRefundCommand command,
        ISaaSPaymentRepository payments,
        IPaymentAuditLogWriter audit,
        IUnitOfWork unitOfWork,
        IMessageBus bus,
        IPaymentAppMetrics metrics,
        ICorrelationContext correlation,
        ILogger<SaaSPayment> logger,
        CancellationToken ct
    )
    {
        var payment = await payments.GetByIdAsync(command.SaaSPaymentId, ct);
        var request = payment?.RefundRequests.FirstOrDefault(candidate => candidate.Id == command.RequestId);
        if (payment is null || request is null)
            return Result.Failure<SaaSPaymentRefundRecord>(
                new Error("SaaSPayment.RefundRequestNotFound", "The refund request does not exist.")
            );

        // Un reintento después de registrar: devuelve lo que ya quedó.
        if (request.Status != RefundRequestStatus.Pending)
            return Result.Success(new SaaSPaymentRefundRecord(KindOf(request.Status), IsVisibleForReview(payment)));

        var nowUtc = DateTime.UtcNow;
        SaaSPaymentRefundRecord record;
        if (command.RejectionCode is { } rejectionCode)
        {
            await RefundRejection.MarkAsync(
                payment,
                request,
                rejectionCode,
                command.FlagRejectionForReview,
                audit,
                metrics,
                correlation,
                logger,
                nowUtc,
                ct
            );
            record = new(SaaSPaymentRefundRecordKind.Rejected, IsVisibleForReview(payment));
        }
        else if (command.Unrecorded)
            record = await ReconcileAsync(
                payment,
                request,
                command,
                "SaaSPayment.RefundOutcomeUnknown",
                audit,
                metrics,
                correlation,
                logger,
                nowUtc,
                ct
            );
        else
        {
            var completed = payment.CompleteRefundRequest(request.Id, command.ProviderRefundReference, nowUtc);
            record = completed.IsSuccess
                ? await RecordedAsync(payment, request, completed.Value, audit, metrics, correlation, nowUtc, ct)
                : await ReconcileAsync(
                    payment,
                    request,
                    command,
                    completed.Error.Code,
                    audit,
                    metrics,
                    correlation,
                    logger,
                    nowUtc,
                    ct
                );
        }

        var operatorAudit = RefundOperatorAudit.For(command.Operator, payment, request, record.Kind, logger);
        await unitOfWork.SaveChangesAsync(ct);
        await PaymentAppOperatorAudit.PublishAsync(bus, operatorAudit);
        return Result.Success(record);
    }

    private static async Task<SaaSPaymentRefundRecord> RecordedAsync(
        SaaSPayment payment,
        RefundRequest request,
        bool addedLine,
        IPaymentAuditLogWriter audit,
        IPaymentAppMetrics metrics,
        ICorrelationContext correlation,
        DateTime nowUtc,
        CancellationToken ct
    )
    {
        metrics.RecordRefunded(payment.ProviderCode.ToString());
        await AuditEntryFactory.AppendAsync(
            audit,
            payment.TenantId,
            nameof(SaaSPayment),
            payment.Id,
            payment.Status == PaymentStatus.Refunded
                ? PaymentAuditAction.SaaSPaymentRefundedFull
                : PaymentAuditAction.SaaSPaymentRefundedPartial,
            request.RequestedByUserId,
            correlation.CorrelationId,
            before: (object?)null,
            after: new
            {
                payment.Status,
                RefundedCents = request.Amount.AmountCents,
                RefundRequestId = request.Id,
                request.ProviderRefundReference,
                // false: la sincronización del proveedor ya lo había registrado.
                AddedRefundLine = addedLine,
            },
            reason: request.Reason,
            nowUtc,
            ct
        );
        return new SaaSPaymentRefundRecord(SaaSPaymentRefundRecordKind.Recorded, IsVisibleForReview(payment));
    }

    private static async Task<SaaSPaymentRefundRecord> ReconcileAsync(
        SaaSPayment payment,
        RefundRequest request,
        RecordSaaSPaymentRefundCommand command,
        string failureCode,
        IPaymentAuditLogWriter audit,
        IPaymentAppMetrics metrics,
        ICorrelationContext correlation,
        ILogger logger,
        DateTime nowUtc,
        CancellationToken ct
    )
    {
        await RefundReconciliation.MarkAsync(
            payment,
            request.Id,
            command.ProviderRefundReference,
            failureCode,
            audit,
            metrics,
            correlation,
            logger,
            nowUtc,
            ct
        );
        return new SaaSPaymentRefundRecord(
            SaaSPaymentRefundRecordKind.NeedsReconciliation,
            IsVisibleForReview(payment)
        );
    }

    internal static bool IsVisibleForReview(SaaSPayment payment) =>
        payment.ReviewRequiredAtUtc is not null && payment.ReviewResolvedAtUtc is null;

    private static SaaSPaymentRefundRecordKind KindOf(RefundRequestStatus status) =>
        status switch
        {
            RefundRequestStatus.Completed => SaaSPaymentRefundRecordKind.Recorded,
            RefundRequestStatus.Rejected => SaaSPaymentRefundRecordKind.Rejected,
            _ => SaaSPaymentRefundRecordKind.NeedsReconciliation,
        };
}
