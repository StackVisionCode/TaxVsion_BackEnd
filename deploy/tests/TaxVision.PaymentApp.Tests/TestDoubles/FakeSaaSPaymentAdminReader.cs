using TaxVision.PaymentApp.Application.Admin.Queries;
using TaxVision.PaymentApp.Domain.Audit;
using TaxVision.PaymentApp.Domain.SaaSPayments;

namespace TaxVision.PaymentApp.Tests.TestDoubles;

/// <summary>Lector admin en memoria: registra el tamaño pedido y devuelve filas y total fijos.</summary>
public sealed class FakeSaaSPaymentAdminReader : ISaaSPaymentAdminReader
{
    public IReadOnlyList<SaaSPayment> Items { get; init; } = [];
    public int TotalCount { get; init; }
    public IReadOnlyList<RevenueRow> Paid { get; init; } = [];
    public IReadOnlyList<RevenueRow> Refunded { get; init; } = [];
    public SaaSPaymentStatusCounts Counts { get; init; } = new(0, 0, 0, 0, 0, 0, 0);
    public IReadOnlyList<PaymentAuditEntry> AuditEntries { get; init; } = [];
    public IReadOnlyList<SavedMethodRow> Methods { get; init; } = [];
    public IReadOnlyList<WebhookEventRow> Webhooks { get; init; } = [];

    public WebhookEventAdminFilter? LastWebhookFilter { get; private set; }
    public int? LastWebhookPageSize { get; private set; }

    public int? RequestedPageSize { get; private set; }
    public SaaSPaymentAdminFilter? RequestedFilter { get; private set; }

    public Task<(IReadOnlyList<SaaSPayment> Items, int TotalCount)> SearchAsync(
        SaaSPaymentAdminFilter filter,
        int page,
        int pageSize,
        CancellationToken ct = default
    )
    {
        RequestedFilter = filter;
        RequestedPageSize = pageSize;
        return Task.FromResult((Items, TotalCount));
    }

    public Task<IReadOnlyList<RevenueRow>> SumPaidAsync(
        DateTime fromUtc,
        DateTime toUtc,
        CancellationToken ct = default
    ) => Task.FromResult(Paid);

    public Task<IReadOnlyList<RevenueRow>> SumRefundedAsync(
        DateTime fromUtc,
        DateTime toUtc,
        CancellationToken ct = default
    ) => Task.FromResult(Refunded);

    public Task<SaaSPaymentStatusCounts> CountByStatusAsync(
        DateTime fromUtc,
        DateTime toUtc,
        CancellationToken ct = default
    ) => Task.FromResult(Counts);

    public Task<IReadOnlyList<PaymentAuditEntry>> ListAuditAsync(Guid paymentId, CancellationToken ct = default) =>
        Task.FromResult(AuditEntries);

    public Task<IReadOnlyList<SavedMethodRow>> ListSavedMethodsAsync(Guid tenantId, CancellationToken ct = default) =>
        Task.FromResult(Methods);

    public Task<(IReadOnlyList<WebhookEventRow> Items, int TotalCount)> SearchWebhooksAsync(
        WebhookEventAdminFilter filter,
        int page,
        int pageSize,
        CancellationToken ct = default
    )
    {
        LastWebhookFilter = filter;
        LastWebhookPageSize = pageSize;
        return Task.FromResult((Webhooks, Webhooks.Count));
    }
}
