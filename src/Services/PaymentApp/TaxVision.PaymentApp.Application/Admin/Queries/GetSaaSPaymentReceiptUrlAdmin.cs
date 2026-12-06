using BuildingBlocks.Messaging.PlatformIntegrationEvents;
using BuildingBlocks.Persistence;
using BuildingBlocks.Results;
using TaxVision.PaymentApp.Application.Abstractions;
using TaxVision.PaymentApp.Application.Platform;
using TaxVision.PaymentApp.Application.SaaSPayments.Queries;
using Wolverine;

namespace TaxVision.PaymentApp.Application.Admin.Queries;

/// <summary>
/// URL firmada y corta del recibo de un cobro de cualquier oficina (NEW-PAY-02). El PDF es el que generó Documents
/// (SaaSReceipt) y guardó CloudStorage; aquí solo se pide la firma con el dueño del archivo.
/// </summary>
public sealed record GetSaaSPaymentReceiptUrlAdminQuery(Guid PaymentId, PlatformOperatorStamp? Operator = null);

public static class GetSaaSPaymentReceiptUrlAdminHandler
{
    public static async Task<Result<ReceiptDownloadUrlResponse>> Handle(
        GetSaaSPaymentReceiptUrlAdminQuery query,
        ISaaSPaymentRepository payments,
        IReceiptDownloadUrlClient downloads,
        IUnitOfWork unitOfWork,
        IMessageBus bus,
        CancellationToken ct
    )
    {
        var payment = await payments.GetByIdAsync(query.PaymentId, ct);
        if (payment is null)
            return Result.Failure<ReceiptDownloadUrlResponse>(
                new Error("SaaSPayment.NotFound", "The payment does not exist.")
            );

        if (payment.ReceiptFileId is not { } fileId)
            return Result.Failure<ReceiptDownloadUrlResponse>(
                new Error("Receipt.NotReady", "The receipt for this payment is not ready yet.")
            );

        // Lectura sensible: el operador abre un documento financiero de la oficina.
        var operatorAudit = PaymentAppOperatorAudit.Build(
            query.Operator,
            PaymentAppOperatorAudit.ReceiptViewed,
            PaymentAppOperatorAudit.SaaSPaymentResource,
            payment.Id.ToString(),
            targetTenantId: payment.TenantId,
            sensitiveRead: true
        );
        if (operatorAudit.IsFailure)
            return Result.Failure<ReceiptDownloadUrlResponse>(operatorAudit.Error);

        var url = await downloads.GetAsync(payment.ReceiptOwnerTenant(), fileId, ct);
        if (url.IsFailure)
            return Result.Failure<ReceiptDownloadUrlResponse>(url.Error);

        if (operatorAudit.Value is not null)
        {
            await unitOfWork.SaveChangesAsync(ct);
            await bus.PublishAsync(operatorAudit.Value);
        }

        return Result.Success(new ReceiptDownloadUrlResponse(url.Value.Url, url.Value.ExpiresAtUtc));
    }
}
