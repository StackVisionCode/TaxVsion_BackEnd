using Microsoft.EntityFrameworkCore;
using TaxVision.Subscription.Application.Abstractions;
using TaxVision.Subscription.Domain.Renewals;
using TaxVision.Subscription.Domain.Subscriptions;

namespace TaxVision.Subscription.Infrastructure.Persistence.Repositories;

public sealed class TenantSubscriptionRepository(SubscriptionDbContext db) : ISubscriptionRepository
{
    public Task<TenantSubscription?> GetByTenantIdAsync(Guid tenantId, CancellationToken ct = default) =>
        WithRenewals(db.Subscriptions)
            .IgnoreQueryFilters()
            .FirstOrDefaultAsync(subscription => subscription.TenantId == tenantId, ct);

    public Task<TenantSubscription?> GetWithFullHistoryAsync(Guid tenantId, CancellationToken ct = default) =>
        db
            .Subscriptions.Include(s => s.Renewals)
            .Include(s => s.PlanChangeRequests)
            .Include(s => s.PendingDowngrades)
            .Include(s => s.Discounts)
            .IgnoreQueryFilters()
            .FirstOrDefaultAsync(subscription => subscription.TenantId == tenantId, ct);

    public async Task AddAsync(TenantSubscription subscription, CancellationToken ct = default) =>
        await db.Subscriptions.AddAsync(subscription, ct);

    public Task<TenantSubscription?> GetByOnboardingIdAsync(Guid onboardingId, CancellationToken ct = default) =>
        WithRenewals(db.Subscriptions)
            .IgnoreQueryFilters()
            .FirstOrDefaultAsync(subscription => subscription.OnboardingId == onboardingId, ct);

    // IgnoreQueryFilters: jobs cross-tenant (RBAC Fase 5) — recorren suscripciones de todos los
    // tenants buscando renovaciones/expiraciones vencidas, nunca sirven una request autenticada.
    public async Task<IReadOnlyList<TenantSubscription>> GetDueForRenewalAsync(
        DateTime nowUtc,
        int batchSize,
        CancellationToken ct = default
    ) =>
        await WithRenewals(db.Subscriptions)
            .IgnoreQueryFilters()
            .Where(s =>
                s.Status == SubscriptionStatus.Active
                && s.BillingHeldAtUtc == null
                && s.NextRenewalAtUtc != null
                && s.NextRenewalAtUtc <= nowUtc
            )
            .OrderBy(s => s.NextRenewalAtUtc)
            .Take(batchSize)
            .ToListAsync(ct);

    public async Task<IReadOnlyList<TenantSubscription>> GetExpiredTrialsAsync(
        DateTime nowUtc,
        int batchSize,
        CancellationToken ct = default
    ) =>
        await db
            .Subscriptions.IgnoreQueryFilters()
            .Where(s =>
                s.Status == SubscriptionStatus.Trialing && s.TrialEndsAtUtc != null && s.TrialEndsAtUtc <= nowUtc
            )
            .OrderBy(s => s.TrialEndsAtUtc)
            .Take(batchSize)
            .ToListAsync(ct);

    public async Task<IReadOnlyList<TenantSubscription>> GetByStatusesAsync(
        IReadOnlyCollection<SubscriptionStatus> statuses,
        Guid afterTenantId,
        int batchSize,
        CancellationToken ct = default
    ) =>
        await db
            .Subscriptions.IgnoreQueryFilters()
            .Where(s => statuses.Contains(s.Status) && s.TenantId.CompareTo(afterTenantId) > 0)
            .OrderBy(s => s.TenantId)
            .Take(batchSize)
            .ToListAsync(ct);

    public async Task<IReadOnlyList<TenantSubscription>> GetSuspendedBeforeAsync(
        DateTime cutoffUtc,
        int batchSize,
        CancellationToken ct = default
    ) =>
        await db
            .Subscriptions.IgnoreQueryFilters()
            .Where(s =>
                s.Status == SubscriptionStatus.Suspended && s.SuspendedAtUtc != null && s.SuspendedAtUtc <= cutoffUtc
            )
            .OrderBy(s => s.SuspendedAtUtc)
            .Take(batchSize)
            .ToListAsync(ct);

    public async Task<IReadOnlyList<TenantSubscription>> GetCancelledPastPeriodEndAsync(
        DateTime nowUtc,
        int batchSize,
        CancellationToken ct = default
    ) =>
        await db
            .Subscriptions.IgnoreQueryFilters()
            .Where(s => s.Status == SubscriptionStatus.Cancelled && s.CurrentPeriodEndUtc <= nowUtc)
            .OrderBy(s => s.CurrentPeriodEndUtc)
            .Take(batchSize)
            .ToListAsync(ct);

    // Con renovaciones: el dominio las mira para no suspender a quien sigue en reintento.
    public async Task<IReadOnlyList<TenantSubscription>> GetActiveWithPeriodEndedBeforeAsync(
        DateTime cutoffUtc,
        int batchSize,
        CancellationToken ct = default
    ) =>
        await WithRenewals(db.Subscriptions)
            .IgnoreQueryFilters()
            .Where(s =>
                s.Status == SubscriptionStatus.Active
                && !s.CancelAtPeriodEnd
                && s.CurrentPeriodEndUtc <= cutoffUtc
                // Retenida, o recién liberada: primero tiene que pasar la renovación.
                && s.BillingHeldAtUtc == null
                && (s.BillingHoldReleasedAtUtc == null || s.BillingHoldReleasedAtUtc <= cutoffUtc)
            )
            .OrderBy(s => s.CurrentPeriodEndUtc)
            .Take(batchSize)
            .ToListAsync(ct);

    public async Task<IReadOnlyList<TenantSubscription>> GetAccessEndingBetweenAsync(
        DateTime fromUtc,
        DateTime toUtc,
        int batchSize,
        CancellationToken ct = default
    ) =>
        await db
            .Subscriptions.IgnoreQueryFilters()
            .Where(s =>
                s.CancelAtPeriodEnd
                && s.Status == SubscriptionStatus.Active
                && s.CurrentPeriodEndUtc >= fromUtc
                && s.CurrentPeriodEndUtc <= toUtc
            )
            .OrderBy(s => s.CurrentPeriodEndUtc)
            .Take(batchSize)
            .ToListAsync(ct);

    public async Task<IReadOnlyList<TenantSubscription>> GetRenewingBetweenAsync(
        DateTime fromUtc,
        DateTime toUtc,
        int batchSize,
        CancellationToken ct = default
    ) =>
        await db
            .Subscriptions.IgnoreQueryFilters()
            .Where(s =>
                s.Status == SubscriptionStatus.Active
                // Una cancelación programada no renueva: se le avisa que TERMINA, no que se le va a cobrar.
                && !s.CancelAtPeriodEnd
                // Oficina suspendida por la plataforma: no se le cobra ni se le avisa la renovación.
                && s.BillingHeldAtUtc == null
                && s.NextRenewalAtUtc != null
                && s.NextRenewalAtUtc >= fromUtc
                && s.NextRenewalAtUtc <= toUtc
            )
            .OrderBy(s => s.NextRenewalAtUtc)
            .Take(batchSize)
            .ToListAsync(ct);

    // IgnoreQueryFilters: query admin cross-tenant (GetPastDueSubscriptionsHandler, PlatformAdmin
    // only) — lista morosos de todos los tenants a propósito.
    public async Task<(IReadOnlyList<TenantSubscription> Items, int TotalCount)> GetPastDueAsync(
        int page,
        int pageSize,
        CancellationToken ct = default
    )
    {
        var query = db
            .Subscriptions.IgnoreQueryFilters()
            .AsNoTracking()
            .Where(s => s.Status == SubscriptionStatus.PastDue);

        var totalCount = await query.CountAsync(ct);
        var items = await query
            .OrderBy(s => s.NextRenewalAtUtc)
            .Skip((page - 1) * pageSize)
            .Take(pageSize)
            .ToListAsync(ct);

        return (items, totalCount);
    }

    // IgnoreQueryFilters: recálculo masivo cross-tenant (PlatformAdmin) — enumera los tenants de un
    // plan por keyset para propagar un cambio de módulos sin offset caro.
    public async Task<IReadOnlyList<Guid>> GetTenantIdsByPlanAsync(
        Guid planId,
        Guid afterTenantId,
        int batchSize,
        CancellationToken ct = default
    ) =>
        await db
            .Subscriptions.IgnoreQueryFilters()
            .AsNoTracking()
            .Where(s => s.PlanId == planId && s.TenantId > afterTenantId)
            .OrderBy(s => s.TenantId)
            .Take(batchSize)
            .Select(s => s.TenantId)
            .ToListAsync(ct);

    public async Task<IReadOnlyList<Guid>> GetTenantIdsAfterAsync(
        Guid afterTenantId,
        int batchSize,
        CancellationToken ct = default
    ) =>
        await db
            .Subscriptions.IgnoreQueryFilters()
            .AsNoTracking()
            .Where(s => s.TenantId > afterTenantId)
            .OrderBy(s => s.TenantId)
            .Take(batchSize)
            .Select(s => s.TenantId)
            .ToListAsync(ct);

    // Una renovación por período crece sin límite: se carga lo abierto, lo Failed (saldar devuelve su clave
    // para que PaymentApp no siga cobrando) y lo del período vigente o siguiente, que sostiene la idempotencia.
    // Un Include filtrado no ve a su padre: el inicio del período vigente sale de una subconsulta.
    private IQueryable<TenantSubscription> WithRenewals(IQueryable<TenantSubscription> query)
    {
        var parents = db.Subscriptions.IgnoreQueryFilters();
        return query
            .Include(s =>
                s.Renewals.Where(renewal =>
                    renewal.Status == RenewalStatus.Scheduled
                    || renewal.Status == RenewalStatus.Processing
                    || renewal.Status == RenewalStatus.RetryScheduled
                    || renewal.Status == RenewalStatus.Failed
                    || renewal.PeriodEndUtc
                        > parents
                            .Where(parent => parent.Id == renewal.TenantSubscriptionId)
                            .Select(parent => parent.CurrentPeriodStartUtc)
                            .First()
                )
            )
            .Include(s => s.PlanChangeRequests)
            .Include(s => s.PendingDowngrades)
            .Include(s => s.Discounts);
    }
}
