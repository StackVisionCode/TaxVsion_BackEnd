using TaxVision.Subscription.Application.Entitlements.Queries;
using TaxVision.Subscription.Domain.Plans;
using TaxVision.Subscription.Domain.Quotas;
using TaxVision.Subscription.Domain.Subscriptions;
using TaxVision.Subscription.Tests.TestDoubles;
using static TaxVision.Subscription.Tests.TestDoubles.CommercialCatalogFixture;

namespace TaxVision.Subscription.Tests.Application;

/// <summary>
/// V2-F6-L03: la configuración efectiva trae lo que el operador necesita para decidir: versión, período, ciclo,
/// cancelación al fin del período, retención de cobro y el modo de cumplimiento de cada clave.
/// </summary>
public sealed class GetEffectiveConfigurationQueryTests
{
    [Fact]
    public async Task Includes_version_period_hold_and_quota_mode()
    {
        var plan = Plan("enterprise");
        var office = ActiveOn(plan);
        var heldAt = DateTime.UtcNow;
        office.ApplyTenantStatus(tenantIsActive: false, tenantVersion: 2, heldAt);
        office.ScheduleCancellation("Moving away", Guid.NewGuid(), DateTime.UtcNow);
        var modes = new InMemoryQuotaModes().With("seats.max", QuotaEnforcementState.Enforce);

        var configuration = (await HandleAsync(office, plan, modes)).Value;

        Assert.Equal(office.Version, configuration.Version);
        Assert.Equal(office.CurrentPeriodStartUtc, configuration.CurrentPeriodStartUtc);
        Assert.Equal(office.CurrentPeriodEndUtc, configuration.CurrentPeriodEndUtc);
        Assert.Equal("Monthly", configuration.BillingCycle);
        Assert.True(configuration.CancelAtPeriodEnd);
        Assert.Equal(heldAt, configuration.BillingHeldAtUtc);
        Assert.Null(configuration.PendingChange);
        Assert.Null(configuration.ActiveDiscount);
        Assert.Empty(configuration.ScheduledMigrations!);
        Assert.Equal("Enforce", configuration.Entries.Single(e => e.Key == "seats.max").QuotaMode);
        Assert.Null(configuration.Entries.Single(e => e.Key == "storage.max_bytes").QuotaMode);
    }

    [Fact]
    public async Task Shows_the_pending_downgrade()
    {
        var plan = Plan("enterprise", monthly: 199m);
        var cheaper = Plan("pro", monthly: 99m);
        var office = ActiveOn(plan);
        office.RequestDowngrade(cheaper, cheaper.GetPublishedVersion()!, null, Guid.NewGuid(), DateTime.UtcNow);

        var configuration = (await HandleAsync(office, plan, new InMemoryQuotaModes(), cheaper)).Value;

        Assert.Equal("Downgrade", configuration.PendingChange!.Kind);
        Assert.Equal("pro", configuration.PendingChange.ToPlanCode);
        Assert.Equal(office.CurrentPeriodEndUtc, configuration.PendingChange.EffectiveAtUtc);
    }

    private static Task<BuildingBlocks.Results.Result<EffectiveConfigurationResponse>> HandleAsync(
        TenantSubscription office,
        SubscriptionPlan plan,
        InMemoryQuotaModes modes,
        params SubscriptionPlan[] others
    ) =>
        GetEffectiveConfigurationHandler.Handle(
            new GetEffectiveConfigurationQuery(office.TenantId),
            new FakeSubscriptionRepo(office),
            new InMemoryPlanRepo([plan, .. others]),
            new FakeModuleRepo(Modules()),
            new FakeSeatRepo(),
            new FakeTenantAddOnRepo(),
            new FakeAddOnDefinitionRepository(),
            new FakeEntitlementOverrideRepo(),
            new FakeSnapshotRepo(),
            new InMemoryCapabilityAvailability(),
            modes,
            new FakeUnitOfWork(),
            new CapturingMessageBus(),
            CancellationToken.None
        );
}
