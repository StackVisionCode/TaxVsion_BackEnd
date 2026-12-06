using BuildingBlocks.Common;
using BuildingBlocks.Persistence;
using BuildingBlocks.Results;
using TaxVision.PaymentApp.Application.Platform;
using TaxVision.PaymentApp.Domain.SaaSPayments;
using Wolverine;

namespace TaxVision.PaymentApp.Application.Admin.Queries;

public static class SearchSaaSPaymentsAdminHandler
{
    public const int MaxPageSize = 100;
    public const int MaxExportRows = 5000;

    public static async Task<Result<PagedResult<SaaSPaymentAdminResponse>>> Handle(
        SearchSaaSPaymentsAdminQuery query,
        ISaaSPaymentAdminReader reader,
        IUnitOfWork unitOfWork,
        IMessageBus bus,
        CancellationToken ct
    )
    {
        var page = Math.Max(query.Page, 1);
        var size = Math.Clamp(query.PageSize, 1, query.IsExport ? MaxExportRows : MaxPageSize);
        var (items, totalCount) = await reader.SearchAsync(
            new SaaSPaymentAdminFilter(query.TenantId, query.Status, query.Type, query.From, query.To, query.DateField),
            page,
            size,
            ct
        );

        // Export de pagos SaaS: lectura sensible que se registra por outbox, sin las filas.
        var operatorAudit = PaymentAppOperatorAudit.Build(
            query.Operator,
            PaymentAppOperatorAudit.PaymentsExported,
            PaymentAppOperatorAudit.SaaSPaymentResource,
            query.TenantId?.ToString() ?? "all-tenants",
            targetTenantId: query.TenantId,
            after: new
            {
                status = query.Status?.ToString(),
                type = query.Type?.ToString(),
                rows = items.Count,
            },
            sensitiveRead: true
        );
        if (operatorAudit.IsFailure)
            return Result.Failure<PagedResult<SaaSPaymentAdminResponse>>(operatorAudit.Error);
        if (operatorAudit.Value is not null)
        {
            await unitOfWork.SaveChangesAsync(ct);
            await bus.PublishAsync(operatorAudit.Value);
        }

        return Result.Success(
            new PagedResult<SaaSPaymentAdminResponse>(items.Select(Map).ToList(), page, size, totalCount)
        );
    }

    private static SaaSPaymentAdminResponse Map(SaaSPayment payment) =>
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
            payment.CreatedAtUtc
        );
}
