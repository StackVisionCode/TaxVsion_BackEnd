using Microsoft.EntityFrameworkCore;
using TaxVision.Subscription.Application.Abstractions;
using TaxVision.Subscription.Application.Admin.Queries;
using TaxVision.Subscription.Domain.AddOns;
using TaxVision.Subscription.Domain.Subscriptions;

namespace TaxVision.Subscription.Infrastructure.Persistence.Repositories;

// IgnoreQueryFilters: listados de plataforma (solo PlatformAdmin), cruzan todas las oficinas a propósito.
public sealed class CommercialListingReader(SubscriptionDbContext db) : ICommercialListingReader
{
    public async Task<(
        IReadOnlyList<SubscriberMigrationSummaryResponse> Items,
        int TotalCount
    )> ListSubscriberMigrationsAsync(Guid planId, int page, int pageSize, CancellationToken ct = default)
    {
        var query = db.SubscriberMigrations.AsNoTracking().IgnoreQueryFilters().Where(m => m.PlanId == planId);
        var total = await query.CountAsync(ct);
        var rows = await query
            .OrderByDescending(m => m.CreatedAtUtc)
            .ThenBy(m => m.Id)
            .Skip((page - 1) * pageSize)
            .Take(pageSize)
            .Select(m => new
            {
                m.Id,
                m.PlanId,
                m.PlanCode,
                m.ToVersionNumber,
                m.Mode,
                m.NoticeDays,
                m.Reason,
                m.Status,
                Offices = m.Offices.Count,
                m.CreatedAtUtc,
                m.CompletedAtUtc,
                m.CancelledAtUtc,
            })
            .ToListAsync(ct);

        return (
            rows.Select(m => new SubscriberMigrationSummaryResponse(
                    m.Id,
                    m.PlanId,
                    m.PlanCode,
                    m.ToVersionNumber,
                    m.Mode.ToString(),
                    m.NoticeDays,
                    m.Reason,
                    m.Status.ToString(),
                    m.Offices,
                    m.CreatedAtUtc,
                    m.CompletedAtUtc,
                    m.CancelledAtUtc
                ))
                .ToList(),
            total
        );
    }

    public async Task<(IReadOnlyList<PriceMigrationSummaryResponse> Items, int TotalCount)> ListPriceMigrationsAsync(
        int page,
        int pageSize,
        CancellationToken ct = default
    )
    {
        var query = db.PriceMigrations.AsNoTracking().IgnoreQueryFilters();
        var total = await query.CountAsync(ct);
        var rows = await query
            .OrderByDescending(m => m.CreatedAtUtc)
            .ThenBy(m => m.Id)
            .Skip((page - 1) * pageSize)
            .Take(pageSize)
            .Select(m => new
            {
                m.Id,
                m.ConceptKind,
                m.ConceptCode,
                m.ConceptName,
                m.ToEditionVersion,
                m.NoticeDays,
                m.Reason,
                m.Status,
                Offices = m.Offices.Count,
                m.CreatedAtUtc,
                m.CompletedAtUtc,
                m.CancelledAtUtc,
            })
            .ToListAsync(ct);

        return (
            rows.Select(m => new PriceMigrationSummaryResponse(
                    m.Id,
                    m.ConceptKind.ToString(),
                    m.ConceptCode,
                    m.ConceptName,
                    m.ToEditionVersion,
                    m.NoticeDays,
                    m.Reason,
                    m.Status.ToString(),
                    m.Offices,
                    m.CreatedAtUtc,
                    m.CompletedAtUtc,
                    m.CancelledAtUtc
                ))
                .ToList(),
            total
        );
    }

    public async Task<(IReadOnlyList<AppliedCatalogRevisionResponse> Items, int TotalCount)> ListCatalogRevisionsAsync(
        int page,
        int pageSize,
        CancellationToken ct = default
    )
    {
        var query = db.CatalogRevisions.AsNoTracking();
        var total = await query.CountAsync(ct);
        var items = await query
            .OrderByDescending(r => r.AppliedAtUtc)
            .ThenBy(r => r.RevisionId)
            .Skip((page - 1) * pageSize)
            .Take(pageSize)
            .Select(r => new AppliedCatalogRevisionResponse(
                r.RevisionId,
                r.Summary,
                r.AppliedAtUtc,
                r.FollowUpPublishedAtUtc
            ))
            .ToListAsync(ct);
        return (items, total);
    }

    public async Task<(IReadOnlyList<EntitlementOverrideAdminResponse> Items, int TotalCount)> SearchOverridesAsync(
        EntitlementOverrideFilter filter,
        int page,
        int pageSize,
        CancellationToken ct = default
    )
    {
        var query = db.TenantEntitlementOverrides.AsNoTracking().IgnoreQueryFilters();
        if (filter.ExpiringBeforeUtc is { } before)
            query = query.Where(o => o.ExpiresAtUtc != null && o.ExpiresAtUtc < before);
        if (filter.Key is { } key)
            query = query.Where(o => o.Key == key);
        if (filter.TenantId is { } tenantId)
            query = query.Where(o => o.TenantId == tenantId);

        var total = await query.CountAsync(ct);
        var rows = await query
            // Las que vencen antes primero; las que no vencen, al final.
            .OrderBy(o => o.ExpiresAtUtc == null)
            .ThenBy(o => o.ExpiresAtUtc)
            .ThenBy(o => o.CreatedAtUtc)
            .ThenBy(o => o.Id)
            .Skip((page - 1) * pageSize)
            .Take(pageSize)
            .ToListAsync(ct);

        return (
            rows.Select(o => new EntitlementOverrideAdminResponse(
                    o.TenantId,
                    o.Key,
                    o.ValueType.ToString(),
                    o.Value,
                    o.Reason,
                    o.ExpiresAtUtc,
                    o.CreatedBy,
                    o.CreatedAtUtc,
                    o.UpdatedAtUtc
                ))
                .ToList(),
            total
        );
    }

    public async Task<(IReadOnlyList<ActiveDiscountAdminResponse> Items, int TotalCount)> ListActiveDiscountsAsync(
        DateTime nowUtc,
        int page,
        int pageSize,
        CancellationToken ct = default
    )
    {
        var query = db.Set<SubscriptionDiscount>()
            .AsNoTracking()
            .IgnoreQueryFilters()
            .Where(d => d.EndedAtUtc == null && (d.EndsAtUtc == null || d.EndsAtUtc > nowUtc));

        var total = await query.CountAsync(ct);
        var rows = await query
            .OrderByDescending(d => d.CreatedAtUtc)
            .ThenBy(d => d.Id)
            .Skip((page - 1) * pageSize)
            .Take(pageSize)
            .ToListAsync(ct);

        return (
            rows.Select(d => new ActiveDiscountAdminResponse(
                    d.Id,
                    d.TenantId,
                    d.Source.ToString(),
                    d.CodeDisplay,
                    d.PercentBasisPoints,
                    d.AmountCents,
                    d.Currency,
                    d.Duration.ToString(),
                    d.Months,
                    d.AppliesTo.ToString(),
                    d.PlanCode,
                    d.Reason,
                    d.StartsAtUtc,
                    d.EndsAtUtc,
                    d.CreatedBy,
                    d.CreatedAtUtc
                ))
                .ToList(),
            total
        );
    }

    public Task<int> CountActiveAddOnPurchasesAsync(Guid addOnDefinitionId, CancellationToken ct = default) =>
        db
            .TenantAddOns.AsNoTracking()
            .IgnoreQueryFilters()
            .CountAsync(
                a =>
                    a.AddOnDefinitionId == addOnDefinitionId
                    && (a.Status == AddOnStatus.Active || a.Status == AddOnStatus.PastDue),
                ct
            );
}
