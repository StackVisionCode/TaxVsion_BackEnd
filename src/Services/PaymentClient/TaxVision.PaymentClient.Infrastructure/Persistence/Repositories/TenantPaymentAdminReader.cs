using Microsoft.EntityFrameworkCore;
using TaxVision.PaymentClient.Application.Admin.Queries;
using TaxVision.PaymentClient.Domain.TenantPayments;

namespace TaxVision.PaymentClient.Infrastructure.Persistence.Repositories;

/// <summary>
/// Lecturas cross-tenant de la consola de plataforma. IgnoreQueryFilters deliberado: el tenant es un filtro
/// opcional, no una restricción (§42.6).
/// </summary>
public sealed class TenantPaymentAdminReader(PaymentClientDbContext db) : ITenantPaymentAdminReader
{
    public async Task<(IReadOnlyList<TenantPayment> Items, int TotalCount)> SearchAsync(
        Guid? tenantId,
        PaymentStatus? status,
        DateTime? from,
        DateTime? to,
        int page,
        int pageSize,
        CancellationToken ct = default
    )
    {
        var query = db.TenantPayments.AsNoTracking().IgnoreQueryFilters();

        if (tenantId is not null)
            query = query.Where(payment => payment.TenantId == tenantId);
        if (status is not null)
            query = query.Where(payment => payment.Status == status);
        if (from is not null)
            query = query.Where(payment => payment.CreatedAtUtc >= from);
        if (to is not null)
            query = query.Where(payment => payment.CreatedAtUtc <= to);

        var total = await query.CountAsync(ct);
        var items = await query
            .OrderByDescending(payment => payment.CreatedAtUtc)
            .Skip((page - 1) * pageSize)
            .Take(pageSize)
            .ToListAsync(ct);
        return (items, total);
    }

    public async Task<IReadOnlyList<ClientPaymentsMonth>> GmvByMonthAsync(
        DateTime fromUtc,
        DateTime toUtc,
        CancellationToken ct = default
    )
    {
        var paid = await db
            .TenantPayments.AsNoTracking()
            .IgnoreQueryFilters()
            .Where(p => p.PaidAtUtc != null && p.PaidAtUtc >= fromUtc && p.PaidAtUtc < toUtc)
            .Select(p => new
            {
                p.PaidAtUtc!.Value.Year,
                p.PaidAtUtc.Value.Month,
                p.Amount.Currency,
                p.Amount.AmountCents,
                Fee = p.SplitPayment == null ? 0L : p.SplitPayment.PlatformFeeAmountCents,
            })
            .GroupBy(p => new
            {
                p.Year,
                p.Month,
                p.Currency,
            })
            .Select(g => new
            {
                g.Key.Year,
                g.Key.Month,
                g.Key.Currency,
                Gmv = g.Sum(p => p.AmountCents),
                Fee = g.Sum(p => p.Fee),
                Count = g.Count(),
            })
            .ToListAsync(ct);

        var failed = await db
            .TenantPayments.AsNoTracking()
            .IgnoreQueryFilters()
            .Where(p => p.Status == PaymentStatus.Failed && p.CreatedAtUtc >= fromUtc && p.CreatedAtUtc < toUtc)
            .GroupBy(p => new
            {
                p.CreatedAtUtc.Year,
                p.CreatedAtUtc.Month,
                p.Amount.Currency,
            })
            .Select(g => new
            {
                g.Key.Year,
                g.Key.Month,
                g.Key.Currency,
                Count = g.Count(),
            })
            .ToListAsync(ct);

        var keys = paid.Select(p => (p.Year, p.Month, p.Currency))
            .Concat(failed.Select(f => (f.Year, f.Month, f.Currency)))
            .Distinct()
            .OrderBy(k => k.Year)
            .ThenBy(k => k.Month)
            .ThenBy(k => k.Currency);

        return keys.Select(k =>
            {
                var p = paid.FirstOrDefault(x => x.Year == k.Year && x.Month == k.Month && x.Currency == k.Currency);
                var f = failed.FirstOrDefault(x => x.Year == k.Year && x.Month == k.Month && x.Currency == k.Currency);
                return new ClientPaymentsMonth(
                    k.Year,
                    k.Month,
                    k.Currency,
                    p?.Gmv ?? 0,
                    p?.Fee ?? 0,
                    p?.Count ?? 0,
                    f?.Count ?? 0
                );
            })
            .ToList();
    }
}
