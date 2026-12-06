using BuildingBlocks.Common;
using BuildingBlocks.Persistence;
using BuildingBlocks.Results;
using TaxVision.PaymentClient.Application.Platform;
using TaxVision.PaymentClient.Domain.TenantPayments;
using Wolverine;

namespace TaxVision.PaymentClient.Application.Admin.Queries;

public static class SearchTenantPaymentsAdminHandler
{
    public const int MaxPageSize = 100;
    public const int MaxExportRows = 5000;

    public static async Task<Result<PagedResult<TenantPaymentAdminResponse>>> Handle(
        SearchTenantPaymentsAdminQuery query,
        ITenantPaymentAdminReader reader,
        IUnitOfWork unitOfWork,
        IMessageBus bus,
        CancellationToken ct
    )
    {
        var page = Math.Max(query.Page, 1);
        var size = Math.Clamp(query.PageSize, 1, query.IsExport ? MaxExportRows : MaxPageSize);
        var (items, totalCount) = await reader.SearchAsync(
            query.TenantId,
            query.Status,
            query.From,
            query.To,
            page,
            size,
            ct
        );

        // Lectura sensible de pagos de clientes finales: se registra por outbox, sin las filas.
        var operatorAudit = PaymentClientOperatorAudit.Build(
            query.Operator,
            query.IsExport ? PaymentClientOperatorAudit.PaymentsExported : PaymentClientOperatorAudit.PaymentsViewed,
            PaymentClientOperatorAudit.TenantPaymentResource,
            query.TenantId?.ToString() ?? "all-tenants",
            targetTenantId: query.TenantId,
            after: new
            {
                status = query.Status?.ToString(),
                page,
                rows = items.Count,
            },
            sensitiveRead: true
        );
        if (operatorAudit.IsFailure)
            return Result.Failure<PagedResult<TenantPaymentAdminResponse>>(operatorAudit.Error);
        if (operatorAudit.Value is not null)
        {
            await unitOfWork.SaveChangesAsync(ct);
            await bus.PublishAsync(operatorAudit.Value);
        }

        return Result.Success(
            new PagedResult<TenantPaymentAdminResponse>(items.Select(Map).ToList(), page, size, totalCount)
        );
    }

    private static TenantPaymentAdminResponse Map(TenantPayment payment) =>
        new(
            payment.Id,
            payment.TenantId,
            payment.Amount.AmountCents,
            payment.Amount.Currency,
            payment.Purpose.Kind.ToString(),
            payment.ProviderCode.ToString(),
            payment.Status.ToString(),
            payment.FailureCode,
            payment.PaidAtUtc,
            payment.CreatedAtUtc
        );
}
