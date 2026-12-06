using Microsoft.EntityFrameworkCore;
using TaxVision.Subscription.Application.Abstractions;
using TaxVision.Subscription.Application.Admin.Queries;
using TaxVision.Subscription.Domain.Subscriptions;

namespace TaxVision.Subscription.Infrastructure.Persistence.Repositories;

// IgnoreQueryFilters: listado de plataforma (solo PlatformAdmin), cruza todas las oficinas a propósito.
public sealed class BillingHoldReader(SubscriptionDbContext db) : IBillingHoldReader
{
    public async Task<(IReadOnlyList<BillingHoldResponse> Items, int TotalCount)> ListAsync(
        int page,
        int pageSize,
        CancellationToken ct = default
    )
    {
        var query = db.Subscriptions.IgnoreQueryFilters().AsNoTracking().Where(s => s.BillingHeldAtUtc != null);

        var totalCount = await query.CountAsync(ct);
        var rows = await query
            .OrderBy(s => s.BillingHeldAtUtc)
            .ThenBy(s => s.TenantId)
            .Skip((page - 1) * pageSize)
            .Take(pageSize)
            .Select(s => new
            {
                s.TenantId,
                s.Id,
                s.PlanCode,
                s.Status,
                BillingHeldAtUtc = s.BillingHeldAtUtc!.Value,
                s.BillingHoldReleasedAtUtc,
                s.BillingHoldTenantVersion,
                s.CancelAtPeriodEnd,
                s.CancellationReason,
            })
            .ToListAsync(ct);

        return (
            rows.Select(row => new BillingHoldResponse(
                    row.TenantId,
                    row.Id,
                    row.PlanCode,
                    row.Status.ToString(),
                    row.BillingHeldAtUtc,
                    row.BillingHoldReleasedAtUtc,
                    row.BillingHoldTenantVersion,
                    row.CancelAtPeriodEnd && row.CancellationReason == TenantSubscription.TenantClosedReason
                ))
                .ToList(),
            totalCount
        );
    }
}
