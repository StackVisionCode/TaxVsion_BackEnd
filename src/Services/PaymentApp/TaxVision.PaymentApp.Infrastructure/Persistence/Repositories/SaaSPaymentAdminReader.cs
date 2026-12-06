using Microsoft.EntityFrameworkCore;
using TaxVision.PaymentApp.Application.Admin.Queries;
using TaxVision.PaymentApp.Domain.Audit;
using TaxVision.PaymentApp.Domain.SaaSPayments;
using TaxVision.PaymentApp.Domain.Webhooks;

namespace TaxVision.PaymentApp.Infrastructure.Persistence.Repositories;

/// <summary>
/// Lecturas cross-tenant de la consola de plataforma. IgnoreQueryFilters: el tenant es un filtro opcional,
/// no una restricción (el filtro ambiental no aplica en este camino).
/// </summary>
public sealed class SaaSPaymentAdminReader(PaymentAppDbContext db) : ISaaSPaymentAdminReader
{
    public async Task<(IReadOnlyList<SaaSPayment> Items, int TotalCount)> SearchAsync(
        SaaSPaymentAdminFilter filter,
        int page,
        int pageSize,
        CancellationToken ct = default
    )
    {
        var query = db.SaaSPayments.AsNoTracking().IgnoreQueryFilters();

        if (filter.TenantId is not null)
            query = query.Where(p => p.TenantId == filter.TenantId);
        if (filter.Status is not null)
            query = query.Where(p => p.Status == filter.Status);
        if (filter.Type is not null)
            query = query.Where(p => p.Type == filter.Type);

        if (filter.DateField == SaaSPaymentDateField.Paid)
        {
            query = query.Where(p => p.PaidAtUtc != null);
            if (filter.From is not null)
                query = query.Where(p => p.PaidAtUtc >= filter.From);
            if (filter.To is not null)
                query = query.Where(p => p.PaidAtUtc <= filter.To);
        }
        else
        {
            if (filter.From is not null)
                query = query.Where(p => p.CreatedAtUtc >= filter.From);
            if (filter.To is not null)
                query = query.Where(p => p.CreatedAtUtc <= filter.To);
        }

        var total = await query.CountAsync(ct);
        var ordered =
            filter.DateField == SaaSPaymentDateField.Paid
                ? query.OrderByDescending(p => p.PaidAtUtc)
                : query.OrderByDescending(p => p.CreatedAtUtc);
        var items = await ordered.Skip((page - 1) * pageSize).Take(pageSize).ToListAsync(ct);
        return (items, total);
    }

    public async Task<IReadOnlyList<RevenueRow>> SumPaidAsync(
        DateTime fromUtc,
        DateTime toUtc,
        CancellationToken ct = default
    )
    {
        var rows = await db
            .SaaSPayments.AsNoTracking()
            .IgnoreQueryFilters()
            .Where(p => p.PaidAtUtc != null && p.PaidAtUtc >= fromUtc && p.PaidAtUtc < toUtc)
            .GroupBy(p => new
            {
                p.PaidAtUtc!.Value.Year,
                p.PaidAtUtc.Value.Month,
                p.Type,
                p.Amount.Currency,
            })
            .Select(g => new
            {
                g.Key.Year,
                g.Key.Month,
                g.Key.Type,
                g.Key.Currency,
                Cents = g.Sum(p => p.Amount.AmountCents),
                Count = g.Count(),
            })
            .ToListAsync(ct);

        return rows.Select(r => new RevenueRow(r.Year, r.Month, r.Type, r.Currency, r.Cents, r.Count)).ToList();
    }

    public async Task<IReadOnlyList<RevenueRow>> SumRefundedAsync(
        DateTime fromUtc,
        DateTime toUtc,
        CancellationToken ct = default
    )
    {
        var rows = await (
            from refund in db.Set<RefundLine>().AsNoTracking().IgnoreQueryFilters()
            join payment in db.SaaSPayments.AsNoTracking().IgnoreQueryFilters()
                on refund.SaaSPaymentId equals payment.Id
            where refund.RefundedAtUtc >= fromUtc && refund.RefundedAtUtc < toUtc
            group refund by new
            {
                refund.RefundedAtUtc.Year,
                refund.RefundedAtUtc.Month,
                payment.Type,
                refund.Amount.Currency,
            } into g
            select new
            {
                g.Key.Year,
                g.Key.Month,
                g.Key.Type,
                g.Key.Currency,
                Cents = g.Sum(r => r.Amount.AmountCents),
                Count = g.Count(),
            }
        ).ToListAsync(ct);

        return rows.Select(r => new RevenueRow(r.Year, r.Month, r.Type, r.Currency, r.Cents, r.Count)).ToList();
    }

    public async Task<SaaSPaymentStatusCounts> CountByStatusAsync(
        DateTime fromUtc,
        DateTime toUtc,
        CancellationToken ct = default
    )
    {
        var inRange = db
            .SaaSPayments.AsNoTracking()
            .IgnoreQueryFilters()
            .Where(p => p.CreatedAtUtc >= fromUtc && p.CreatedAtUtc < toUtc);

        var byStatus = await inRange
            .GroupBy(p => p.Status)
            .Select(g => new { Status = g.Key, Count = g.Count() })
            .ToDictionaryAsync(x => x.Status, x => x.Count, ct);
        var inDunning = await inRange.CountAsync(p => p.Status == PaymentStatus.Failed && p.NextRetryAtUtc != null, ct);
        var reviewPending = await inRange.CountAsync(
            p => p.ReviewRequiredAtUtc != null && p.ReviewResolvedAtUtc == null,
            ct
        );

        int Of(PaymentStatus status) => byStatus.GetValueOrDefault(status);

        return new SaaSPaymentStatusCounts(
            Of(PaymentStatus.Succeeded),
            Of(PaymentStatus.Failed),
            inDunning,
            Of(PaymentStatus.Refunded),
            Of(PaymentStatus.PartiallyRefunded),
            Of(PaymentStatus.ChargedBack),
            reviewPending
        );
    }

    private const int MaxAuditRows = 500;

    public async Task<IReadOnlyList<PaymentAuditEntry>> ListAuditAsync(
        Guid paymentId,
        CancellationToken ct = default
    ) =>
        await db
            .AuditEntries.AsNoTracking()
            .IgnoreQueryFilters()
            .Where(e => e.AggregateId == paymentId)
            .OrderBy(e => e.OccurredAtUtc)
            .Take(MaxAuditRows)
            .ToListAsync(ct);

    public async Task<IReadOnlyList<SavedMethodRow>> ListSavedMethodsAsync(
        Guid tenantId,
        CancellationToken ct = default
    )
    {
        var customers = await db
            .TenantProviderCustomers.AsNoTracking()
            .IgnoreQueryFilters()
            .Include(c => c.SavedMethods)
            .Where(c => c.TenantId == tenantId)
            .ToListAsync(ct);

        return customers.SelectMany(c => c.SavedMethods.Select(m => new SavedMethodRow(c.ProviderCode, m))).ToList();
    }

    public async Task<(IReadOnlyList<WebhookEventRow> Items, int TotalCount)> SearchWebhooksAsync(
        WebhookEventAdminFilter filter,
        int page,
        int pageSize,
        CancellationToken ct = default
    )
    {
        var statuses = filter.Statuses.ToList();
        var query = db.WebhookEvents.AsNoTracking().Where(w => statuses.Contains(w.Status));
        if (filter.Provider is not null)
            query = query.Where(w => w.ProviderCode == filter.Provider);
        if (filter.From is not null)
            query = query.Where(w => w.ReceivedAtUtc >= filter.From);
        if (filter.To is not null)
            query = query.Where(w => w.ReceivedAtUtc <= filter.To);

        var total = await query.CountAsync(ct);
        // Proyección sin RawPayload ni SignatureHeader; la oficina sale del cobro relacionado.
        var items = await (
            from w in query.OrderByDescending(w => w.ReceivedAtUtc).Skip((page - 1) * pageSize).Take(pageSize)
            join p in db.SaaSPayments.IgnoreQueryFilters() on w.RelatedSaaSPaymentId equals p.Id into related
            from p in related.DefaultIfEmpty()
            orderby w.ReceivedAtUtc descending
            select new WebhookEventRow(
                w.Id,
                w.ProviderCode,
                w.ProviderEventId,
                w.EventType,
                w.Status,
                w.ProcessingError,
                w.ReceivedAtUtc,
                w.ProcessedAtUtc,
                w.RelatedSaaSPaymentId,
                p == null ? null : p.TenantId
            )
        ).ToListAsync(ct);
        return (items, total);
    }
}
