using BuildingBlocks.Messaging.SubscriptionIntegrationEvents;
using Microsoft.Extensions.Logging.Abstractions;
using TaxVision.Subscription.Application.Abstractions;
using TaxVision.Subscription.Application.AddOns;
using TaxVision.Subscription.Domain.AddOns;
using TaxVision.Subscription.Domain.Catalog;
using TaxVision.Subscription.Domain.Entitlements;
using TaxVision.Subscription.Domain.Plans;
using TaxVision.Subscription.Domain.ValueObjects;
using TaxVision.Subscription.Tests.TestDoubles;
using Xunit;

namespace TaxVision.Subscription.Tests.Application;

// D-61 (PW-26): un add-on cuyo requisito el plan nuevo ya no da se cancela al final de su período, con aviso.
public sealed class AddOnPrerequisiteReviewTests
{
    [Fact]
    public async Task Cancels_at_period_end_the_addon_whose_prerequisite_the_new_plan_lacks()
    {
        var tenantId = Guid.NewGuid();
        var (lostDef, lost) = AddOnRequiring(tenantId, "mailbox.extra", "feature.shared_mailbox");
        var (keptDef, kept) = AddOnRequiring(tenantId, "drive.extra", "feature.external_drive");
        var bus = new CapturingMessageBus();

        await AddOnPrerequisiteReview.CancelUnsupportedAsync(
            tenantId,
            PlanVersionGranting("feature.external_drive"),
            new FakeTenantAddOnRepo([lost, kept]),
            new FakeAddOnDefinitionRepository(lostDef, keptDef),
            new Catalog(Module.Create("wallet", "Wallet", "Wallet module").Value),
            new NoOverrides(),
            bus,
            "corr-1",
            Guid.Empty,
            DateTime.UtcNow,
            NullLogger.Instance,
            CancellationToken.None
        );

        Assert.Equal(AddOnStatus.Cancelled, lost.Status);
        Assert.Equal(AddOnStatus.Active, kept.Status);
        Assert.Equal("mailbox.extra", Assert.Single(bus.Published.OfType<AddOnCancelledIntegrationEvent>()).AddOnCode);
        var notice = Assert.Single(bus.Published.OfType<AddOnPrerequisiteLostIntegrationEvent>());
        Assert.Equal("feature.shared_mailbox", notice.MissingKey);
        Assert.Equal(lost.CurrentPeriodEndUtc, notice.AccessUntilUtc);
    }

    [Fact]
    public async Task Without_the_module_catalog_nothing_is_cancelled()
    {
        var tenantId = Guid.NewGuid();
        var (def, addOn) = AddOnRequiring(tenantId, "mailbox.extra", "feature.shared_mailbox");
        var bus = new CapturingMessageBus();

        await AddOnPrerequisiteReview.CancelUnsupportedAsync(
            tenantId,
            PlanVersionGranting("feature.external_drive"),
            new FakeTenantAddOnRepo([addOn]),
            new FakeAddOnDefinitionRepository(def),
            new Catalog(),
            new NoOverrides(),
            bus,
            "corr-1",
            Guid.Empty,
            DateTime.UtcNow,
            NullLogger.Instance,
            CancellationToken.None
        );

        Assert.Equal(AddOnStatus.Active, addOn.Status);
        Assert.Empty(bus.Published);
    }

    private static SubscriptionPlanVersion PlanVersionGranting(string key)
    {
        var version = SubscriptionPlanVersion.Create(Guid.NewGuid(), 1, 14, [BillingCycle.Monthly]).Value;
        version.AddFeature(PlanFeature.Create(version.Id, EntitlementKey.Create(key).Value, true, key).Value);
        return version;
    }

    private static (AddOnDefinition Definition, TenantAddOn AddOn) AddOnRequiring(
        Guid tenantId,
        string code,
        string prerequisite
    )
    {
        var nowUtc = DateTime.UtcNow;
        var def = AddOnDefinition
            .Create(
                AddOnCode.Create(code).Value,
                code,
                code,
                "quota",
                false,
                [BillingCycle.Monthly],
                Guid.Empty,
                nowUtc
            )
            .Value;
        def.AddEntitlementDefinition(
            AddOnEntitlementDefinition
                .Create(
                    def.Id,
                    EntitlementKey.Create("storage.max_bytes").Value,
                    EntitlementValueType.Long,
                    "100",
                    AddOnMergeStrategy.Sum
                )
                .Value
        );
        def.SeedPrerequisites(AddOnPrerequisiteSet.Create([prerequisite], anyOf: null).Value, Guid.Empty, nowUtc);
        def.Publish(Guid.Empty, nowUtc);
        var addOn = TenantAddOn
            .Purchase(tenantId, def, 1, Money.Create(9m, "USD").Value, BillingCycle.Monthly, true, Guid.Empty, nowUtc)
            .Value;
        return (def, addOn);
    }

    private sealed class Catalog(params Module[] modules) : IModuleRepository
    {
        public Task<IReadOnlyList<Module>> GetAllAsync(CancellationToken ct = default) =>
            Task.FromResult<IReadOnlyList<Module>>(modules);

        public Task<Module?> GetByCodeAsync(string code, CancellationToken ct = default) =>
            Task.FromResult<Module?>(null);

        public Task<Module?> GetByCodeForUpdateAsync(string code, CancellationToken ct = default) =>
            Task.FromResult<Module?>(null);

        public Task AddAsync(Module module, CancellationToken ct = default) => Task.CompletedTask;
    }

    private sealed class NoOverrides : ITenantEntitlementOverrideRepository
    {
        public Task<IReadOnlyList<TenantEntitlementOverride>> GetByTenantIdAsync(
            Guid tenantId,
            CancellationToken ct = default
        ) => Task.FromResult<IReadOnlyList<TenantEntitlementOverride>>([]);

        public Task<TenantEntitlementOverride?> GetForUpdateAsync(
            Guid tenantId,
            string key,
            CancellationToken ct = default
        ) => Task.FromResult<TenantEntitlementOverride?>(null);

        public Task AddAsync(TenantEntitlementOverride item, CancellationToken ct = default) => Task.CompletedTask;

        public void Remove(TenantEntitlementOverride item) { }

        public Task<IReadOnlyList<TenantEntitlementOverride>> ListExpiryPendingAsync(
            DateTime nowUtc,
            int take,
            CancellationToken ct = default
        ) => Task.FromResult<IReadOnlyList<TenantEntitlementOverride>>([]);
    }
}
