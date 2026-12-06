using BuildingBlocks.Tenancy;
using Microsoft.EntityFrameworkCore;
using TaxVision.Subscription.Application.Admin.Queries;
using TaxVision.Subscription.Application.Common;
using TaxVision.Subscription.Domain.AddOns;
using TaxVision.Subscription.Domain.Metrics;
using TaxVision.Subscription.Domain.Subscriptions;

namespace TaxVision.Subscription.Infrastructure.Persistence.Repositories;

// IgnoreQueryFilters: métricas de plataforma (solo PlatformAdmin), cruzan oficinas a propósito.
public sealed class CommercialMetricsReader(SubscriptionDbContext db) : ICommercialMetricsReader
{
    public async Task<IReadOnlyList<SubscriptionMetricRow>> ListSubscriptionsAsync(CancellationToken ct = default) =>
        await db
            .Subscriptions.IgnoreQueryFilters()
            .AsNoTracking()
            .Where(s => s.TenantId != PlatformTenant.Id)
            .Select(s => new SubscriptionMetricRow(
                s.TenantId,
                s.PlanCode,
                s.Status,
                s.CreatedAtUtc,
                s.CancelledAtUtc,
                s.ExpiredAtUtc
            ))
            .ToListAsync(ct);

    public async Task<IReadOnlyList<MrrOffice>> ListMrrOfficesAsync(DateTime nowUtc, CancellationToken ct = default)
    {
        // Solo las que pueden contar; la fórmula decide el resto (retención y cierre).
        var subscriptions = await db
            .Subscriptions.IgnoreQueryFilters()
            .AsNoTracking()
            .Include(s => s.Discounts)
            .Where(s =>
                s.TenantId != PlatformTenant.Id
                && (s.Status == SubscriptionStatus.Active || s.Status == SubscriptionStatus.PastDue)
            )
            .ToListAsync(ct);
        if (subscriptions.Count == 0)
            return [];

        var versionIds = subscriptions.Select(s => s.PlanVersionId).Distinct().ToList();
        var versions = await db
            .Plans.AsNoTracking()
            .SelectMany(p => p.Versions)
            .Where(v => versionIds.Contains(v.Id))
            .Include(v => v.PriceTiers)
            .ToListAsync(ct);
        var addOns = (
            await db
                .TenantAddOns.IgnoreQueryFilters()
                .AsNoTracking()
                .Where(a => a.Status == AddOnStatus.Active || a.Status == AddOnStatus.PastDue)
                .ToListAsync(ct)
        ).ToLookup(a => a.TenantId);

        return subscriptions
            .Select(s =>
            {
                var version = versions.FirstOrDefault(v => v.Id == s.PlanVersionId);
                var basePrice = version is null
                    ? null
                    : PlanPricing.ResolveBaseSubscriptionPrice(version, s.BillingCycle);
                return MrrOfficeFactory.From(s, basePrice, addOns[s.TenantId], nowUtc);
            })
            .ToList();
    }
}
