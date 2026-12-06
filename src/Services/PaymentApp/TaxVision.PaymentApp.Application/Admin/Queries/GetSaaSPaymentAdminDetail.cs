using BuildingBlocks.Results;
using TaxVision.PaymentApp.Application.Abstractions;
using TaxVision.PaymentApp.Domain.SaaSPayments;

namespace TaxVision.PaymentApp.Application.Admin.Queries;

/// <summary>Detalle de un cobro de cualquier oficina (NEW-PAY-01).</summary>
public sealed record GetSaaSPaymentAdminDetailQuery(Guid PaymentId);

public sealed record SaaSPaymentLineAdminResponse(
    string Description,
    int Quantity,
    long UnitAmountCents,
    long TotalCents,
    long? DiscountAmountCents
);

/// <summary>Intento de cobro: solo el código del proveedor, nunca el cuerpo crudo de su respuesta.</summary>
public sealed record SaaSPaymentAttemptAdminResponse(int AttemptNumber, DateTime AttemptedAtUtc, string? ProviderCode);

public sealed record SaaSPaymentRefundAdminResponse(
    Guid RefundLineId,
    long AmountCents,
    string Currency,
    string Reason,
    Guid RequestedByUserId,
    DateTime RefundedAtUtc
);

public sealed record SaaSPaymentRefundRequestAdminResponse(
    Guid RefundRequestId,
    long AmountCents,
    string Currency,
    string Status,
    DateTime RequestedAtUtc
);

public sealed record SaaSPaymentAdminDetailResponse(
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
    DateTime CreatedAtUtc,
    long? DiscountAmountCents,
    string? DiscountLabel,
    long RefundedTotalCents,
    string? Concept,
    Guid TargetAggregateId,
    bool LegalHold,
    DateTime? ChargedBackAtUtc,
    string? ChargebackOutcome,
    bool HasReceipt,
    IReadOnlyList<SaaSPaymentLineAdminResponse> Lines,
    IReadOnlyList<SaaSPaymentAttemptAdminResponse> Attempts,
    IReadOnlyList<SaaSPaymentRefundAdminResponse> Refunds,
    IReadOnlyList<SaaSPaymentRefundRequestAdminResponse> RefundRequests
);

public static class GetSaaSPaymentAdminDetailHandler
{
    public static async Task<Result<SaaSPaymentAdminDetailResponse>> Handle(
        GetSaaSPaymentAdminDetailQuery query,
        ISaaSPaymentRepository payments,
        CancellationToken ct
    )
    {
        var payment = await payments.GetByIdAsync(query.PaymentId, ct);
        return payment is null
            ? Result.Failure<SaaSPaymentAdminDetailResponse>(
                new Error("SaaSPayment.NotFound", "The payment does not exist.")
            )
            : Result.Success(Map(payment));
    }

    public static SaaSPaymentAdminDetailResponse Map(SaaSPayment payment) =>
        new(
            payment.Id,
            payment.TenantId,
            payment.Status.ToString(),
            payment.Type.ToString(),
            payment.Amount.AmountCents,
            payment.Amount.Currency,
            payment.ProviderCode.ToString(),
            payment.ExternalChargeReference?.Value,
            payment.FailureCode,
            payment.NextRetryAtUtc,
            payment.PaidAtUtc,
            payment.CreatedAtUtc,
            payment.DiscountAmountCents,
            payment.DiscountLabel,
            payment.RefundedAmountCents,
            payment.Concept?.DisplayName,
            payment.TargetAggregateId,
            payment.IsLegalHeld,
            payment.ChargedBackAtUtc,
            payment.ChargebackOutcome?.ToString(),
            payment.ReceiptFileId is not null,
            payment
                .Lines.Select(l => new SaaSPaymentLineAdminResponse(
                    l.Description,
                    l.Quantity,
                    l.UnitAmountCents,
                    l.AmountCents,
                    l.DiscountAmountCents
                ))
                .ToList(),
            payment
                .Attempts.OrderBy(a => a.AttemptNumber)
                .Select(a => new SaaSPaymentAttemptAdminResponse(
                    a.AttemptNumber,
                    a.AttemptedAtUtc,
                    a.ProviderResponseCode
                ))
                .ToList(),
            payment
                .Refunds.OrderBy(r => r.RefundedAtUtc)
                .Select(r => new SaaSPaymentRefundAdminResponse(
                    r.Id,
                    r.Amount.AmountCents,
                    r.Amount.Currency,
                    r.Reason,
                    r.RequestedByUserId,
                    r.RefundedAtUtc
                ))
                .ToList(),
            payment
                .RefundRequests.OrderBy(r => r.CreatedAtUtc)
                .Select(r => new SaaSPaymentRefundRequestAdminResponse(
                    r.Id,
                    r.Amount.AmountCents,
                    r.Amount.Currency,
                    r.Status.ToString(),
                    r.CreatedAtUtc
                ))
                .ToList()
        );
}
