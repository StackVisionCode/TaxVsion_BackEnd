using TaxVision.Subscription.Application.Abstractions;
using TaxVision.Subscription.Domain.AddOns;
using TaxVision.Subscription.Domain.Catalog;
using TaxVision.Subscription.Domain.Entitlements;
using TaxVision.Subscription.Domain.Plans;
using TaxVision.Subscription.Domain.Seats;
using TaxVision.Subscription.Domain.Subscriptions;

namespace TaxVision.Subscription.Tests.TestDoubles;

/// <summary>Fakes en memoria para ejercitar el EntitlementSnapshotBuilder / RecalculateEntitlements
/// sin EF. Solo implementan lo que el builder consulta; el resto de la superficie lanza.</summary>
public sealed class FakeSubscriptionRepo(TenantSubscription? subscription) : ISubscriptionRepository
{
    // Lo sembrado se considera ya guardado: sus eventos de dominio ya salieron.
    private readonly bool _seeded = ClearSeededEvents(subscription);

    private static bool ClearSeededEvents(TenantSubscription? seeded)
    {
        seeded?.ClearDomainEvents();
        return true;
    }

    public Task<TenantSubscription?> GetWithFullHistoryAsync(Guid tenantId, CancellationToken ct = default) =>
        GetByTenantIdAsync(tenantId, ct);

    public Task<TenantSubscription?> GetByTenantIdAsync(Guid tenantId, CancellationToken ct = default) =>
        Task.FromResult(subscription);

    public Task AddAsync(TenantSubscription s, CancellationToken ct = default) => throw new NotSupportedException();

    public Task<TenantSubscription?> GetByOnboardingIdAsync(Guid onboardingId, CancellationToken ct = default) =>
        throw new NotSupportedException();

    public Task<IReadOnlyList<TenantSubscription>> GetDueForRenewalAsync(
        DateTime n,
        int b,
        CancellationToken ct = default
    ) => throw new NotSupportedException();

    public Task<IReadOnlyList<TenantSubscription>> GetExpiredTrialsAsync(
        DateTime n,
        int b,
        CancellationToken ct = default
    ) => throw new NotSupportedException();

    public Task<IReadOnlyList<TenantSubscription>> GetSuspendedBeforeAsync(
        DateTime c,
        int b,
        CancellationToken ct = default
    ) => throw new NotSupportedException();

    // El job de anti-entropía no participa en este test.
    public Task<IReadOnlyList<TenantSubscription>> GetByStatusesAsync(
        IReadOnlyCollection<SubscriptionStatus> statuses,
        Guid afterTenantId,
        int batchSize,
        CancellationToken ct = default
    ) => throw new NotSupportedException();

    public Task<IReadOnlyList<TenantSubscription>> GetActiveWithPeriodEndedBeforeAsync(
        DateTime cutoffUtc,
        int batchSize,
        CancellationToken ct = default
    ) => Task.FromResult<IReadOnlyList<TenantSubscription>>([]);

    public Task<IReadOnlyList<TenantSubscription>> GetCancelledPastPeriodEndAsync(
        DateTime n,
        int b,
        CancellationToken ct = default
    ) => throw new NotSupportedException();

    public Task<IReadOnlyList<TenantSubscription>> GetRenewingBetweenAsync(
        DateTime f,
        DateTime t,
        int b,
        CancellationToken ct = default
    ) => throw new NotSupportedException();

    public Task<IReadOnlyList<TenantSubscription>> GetAccessEndingBetweenAsync(
        DateTime fromUtc,
        DateTime toUtc,
        int batchSize,
        CancellationToken ct = default
    ) => throw new NotSupportedException();

    public Task<(IReadOnlyList<TenantSubscription> Items, int TotalCount)> GetPastDueAsync(
        int p,
        int s,
        CancellationToken ct = default
    ) => throw new NotSupportedException();

    public Task<IReadOnlyList<Guid>> GetTenantIdsByPlanAsync(Guid p, Guid a, int b, CancellationToken ct = default) =>
        throw new NotSupportedException();

    public Task<IReadOnlyList<Guid>> GetTenantIdsAfterAsync(Guid a, int b, CancellationToken ct = default) =>
        throw new NotSupportedException();
}

public sealed class FakePlanRepo(SubscriptionPlan? plan) : IPlanRepository
{
    public Task<IReadOnlyList<SubscriptionPlan>> GetPublishedAsync(CancellationToken ct = default) =>
        throw new NotSupportedException();

    public Task<IReadOnlyList<SubscriptionPlan>> GetOnSaleAsync(CancellationToken ct = default) =>
        throw new NotSupportedException();

    public Task<SubscriptionPlan?> GetByCodeAsync(string code, CancellationToken ct = default) =>
        Task.FromResult(plan is not null && plan.Code.Value == code ? plan : null);

    public Task<SubscriptionPlan?> GetByIdAsync(Guid planId, CancellationToken ct = default) =>
        Task.FromResult(plan is not null && plan.Id == planId ? plan : null);

    public Task<SubscriptionPlan?> GetByIdForUpdateAsync(Guid planId, CancellationToken ct = default) =>
        Task.FromResult(plan is not null && plan.Id == planId ? plan : null);

    public Task<IReadOnlyList<SubscriptionPlan>> GetAllAsync(CancellationToken ct = default) =>
        throw new NotSupportedException();

    public Task AddAsync(SubscriptionPlan p, CancellationToken ct = default) => throw new NotSupportedException();

    public Task<bool> ExistsByCodeAsync(string code, CancellationToken ct = default) => Task.FromResult(false);
}

public sealed class FakeModuleRepo(params Module[] modules) : IModuleRepository
{
    private readonly List<Module> _modules = [.. modules];

    public Task<IReadOnlyList<Module>> GetAllAsync(CancellationToken ct = default) =>
        Task.FromResult<IReadOnlyList<Module>>(_modules);

    public Task<Module?> GetByCodeAsync(string code, CancellationToken ct = default) =>
        Task.FromResult(_modules.FirstOrDefault(module => module.Code == code));

    public Task<Module?> GetByCodeForUpdateAsync(string code, CancellationToken ct = default) =>
        GetByCodeAsync(code, ct);

    public Task AddAsync(Module module, CancellationToken ct = default)
    {
        _modules.Add(module);
        return Task.CompletedTask;
    }
}

public sealed class FakeSeatRepo(IReadOnlyList<SubscriptionSeat>? seats = null) : ISubscriptionSeatRepository
{
    private readonly IReadOnlyList<SubscriptionSeat> _seats = seats ?? [];

    public Task<IReadOnlyList<SubscriptionSeat>> GetByTenantIdAsync(Guid tenantId, CancellationToken ct = default) =>
        Task.FromResult(_seats);

    public Task<IReadOnlyList<SubscriptionSeat>> GetByTenantIdForUpdateAsync(
        Guid tenantId,
        CancellationToken ct = default
    ) => Task.FromResult(_seats);

    public Task<SubscriptionSeat?> GetByIdAsync(Guid id, Guid t, CancellationToken ct = default) =>
        throw new NotSupportedException();

    public Task AddAsync(SubscriptionSeat seat, CancellationToken ct = default) => throw new NotSupportedException();

    public Task<IReadOnlyList<SubscriptionSeat>> GetDueForRenewalAsync(
        DateTime n,
        int b,
        CancellationToken ct = default
    ) => throw new NotSupportedException();

    public Task<IReadOnlyList<SubscriptionSeat>> GetSuspendedBeforeAsync(
        DateTime c,
        int b,
        CancellationToken ct = default
    ) => throw new NotSupportedException();

    public Task<IReadOnlyList<SubscriptionSeat>> GetCancelledPastPeriodEndAsync(
        DateTime n,
        int b,
        CancellationToken ct = default
    ) => throw new NotSupportedException();

    public Task<IReadOnlyList<SubscriptionSeat>> GetRenewingBetweenAsync(
        DateTime f,
        DateTime t,
        int b,
        CancellationToken ct = default
    ) => throw new NotSupportedException();

    public Task<(IReadOnlyList<SubscriptionSeat> Items, int TotalCount)> GetExpiredAsync(
        int p,
        int s,
        CancellationToken ct = default
    ) => throw new NotSupportedException();
}

public sealed class FakeTenantAddOnRepo(IReadOnlyList<TenantAddOn>? addOns = null) : ITenantAddOnRepository
{
    private readonly List<TenantAddOn> _addOns = [.. addOns ?? []];

    /// <summary>Lo que la compra dejó guardado.</summary>
    public IReadOnlyList<TenantAddOn> Added => _added;

    private readonly List<TenantAddOn> _added = [];

    public Task<IReadOnlyList<TenantAddOn>> GetByTenantIdAsync(Guid tenantId, CancellationToken ct = default) =>
        Task.FromResult<IReadOnlyList<TenantAddOn>>(_addOns);

    public Task<IReadOnlyList<TenantAddOn>> GetByTenantIdForUpdateAsync(
        Guid tenantId,
        CancellationToken ct = default
    ) => Task.FromResult<IReadOnlyList<TenantAddOn>>(_addOns);

    public Task<TenantAddOn?> GetByIdAsync(Guid id, Guid t, CancellationToken ct = default) =>
        Task.FromResult(_addOns.FirstOrDefault(a => a.Id == id && a.TenantId == t));

    public Task AddAsync(TenantAddOn addOn, CancellationToken ct = default)
    {
        _added.Add(addOn);
        _addOns.Add(addOn);
        return Task.CompletedTask;
    }

    public Task<IReadOnlyList<TenantAddOn>> GetDueForRenewalAsync(DateTime n, int b, CancellationToken ct = default) =>
        throw new NotSupportedException();

    public Task<IReadOnlyList<TenantAddOn>> GetSuspendedBeforeAsync(
        DateTime c,
        int b,
        CancellationToken ct = default
    ) => throw new NotSupportedException();

    public Task<IReadOnlyList<TenantAddOn>> GetCancelledPastPeriodEndAsync(
        DateTime n,
        int b,
        CancellationToken ct = default
    ) => throw new NotSupportedException();
}

public sealed class FakeSnapshotRepo(TenantEntitlementSnapshot? existing = null) : ITenantEntitlementSnapshotRepository
{
    public TenantEntitlementSnapshot? Upserted { get; private set; }

    public Task<TenantEntitlementSnapshot?> GetByTenantIdAsync(Guid tenantId, CancellationToken ct = default) =>
        Task.FromResult(existing);

    public Task UpsertAsync(
        TenantEntitlementSnapshot snapshot,
        long expectedPreviousRevision,
        CancellationToken ct = default
    )
    {
        Upserted = snapshot;
        return Task.CompletedTask;
    }
}

public sealed class FakeEntitlementOverrideRepo(params TenantEntitlementOverride[] items)
    : ITenantEntitlementOverrideRepository
{
    private readonly List<TenantEntitlementOverride> _items = [.. items];

    public IReadOnlyList<TenantEntitlementOverride> Items => _items;

    public Task<IReadOnlyList<TenantEntitlementOverride>> GetByTenantIdAsync(
        Guid tenantId,
        CancellationToken ct = default
    ) => Task.FromResult<IReadOnlyList<TenantEntitlementOverride>>(_items.Where(i => i.TenantId == tenantId).ToList());

    public Task<TenantEntitlementOverride?> GetForUpdateAsync(
        Guid tenantId,
        string key,
        CancellationToken ct = default
    ) => Task.FromResult(_items.FirstOrDefault(i => i.TenantId == tenantId && i.Key == key));

    public Task AddAsync(TenantEntitlementOverride item, CancellationToken ct = default)
    {
        _items.Add(item);
        return Task.CompletedTask;
    }

    public void Remove(TenantEntitlementOverride item) => _items.Remove(item);

    public Task<IReadOnlyList<TenantEntitlementOverride>> ListExpiryPendingAsync(
        DateTime nowUtc,
        int take,
        CancellationToken ct = default
    ) =>
        Task.FromResult<IReadOnlyList<TenantEntitlementOverride>>(
            _items
                .Where(i => i.ExpiresAtUtc <= nowUtc && i.ExpiryAppliedAtUtc is null)
                .OrderBy(i => i.ExpiresAtUtc)
                .Take(take)
                .ToList()
        );
}
