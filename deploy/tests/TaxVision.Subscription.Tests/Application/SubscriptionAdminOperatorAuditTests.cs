using System.Text.Json;
using BuildingBlocks.Caching;
using Microsoft.Extensions.Logging.Abstractions;
using TaxVision.Subscription.Application.Catalog.Migrations;
using TaxVision.Subscription.Application.Catalog.PriceMigrations;
using TaxVision.Subscription.Application.Entitlements;
using TaxVision.Subscription.Application.Entitlements.Commands.RecalculateEntitlements;
using TaxVision.Subscription.Application.Entitlements.Commands.RecalculateEntitlementsForAllPlans;
using TaxVision.Subscription.Application.Entitlements.Commands.RecalculateEntitlementsForPlan;
using TaxVision.Subscription.Application.Entitlements.Overrides;
using TaxVision.Subscription.Application.Entitlements.Queries;
using TaxVision.Subscription.Application.Platform;
using TaxVision.Subscription.Application.RateLimiting.Commands.ReviseDefaultRateLimit;
using TaxVision.Subscription.Application.RateLimiting.Commands.UpsertPlanRateLimit;
using TaxVision.Subscription.Application.Subscriptions.Commands.Reactivate;
using TaxVision.Subscription.Application.Subscriptions.Commands.Renew;
using TaxVision.Subscription.Application.Subscriptions.Commands.Suspend;
using TaxVision.Subscription.Application.Subscriptions.Discounts;
using TaxVision.Subscription.Domain.Entitlements;
using TaxVision.Subscription.Domain.Migrations;
using TaxVision.Subscription.Domain.Pricing;
using TaxVision.Subscription.Domain.RateLimiting;
using TaxVision.Subscription.Domain.Settings;
using TaxVision.Subscription.Domain.Subscriptions;
using TaxVision.Subscription.Domain.ValueObjects;
using TaxVision.Subscription.Tests.TestDoubles;
using RateLimitCategory = BuildingBlocks.RateLimiting.RateLimitCategory;

namespace TaxVision.Subscription.Tests.Application;

/// <summary>
/// V2-F2-L05: las acciones de soporte sobre suscripciones, límites, descuentos y migraciones quedan en la auditoría de
/// plataforma cuando las hace un operador (con sello). Sin sello no se registra nada.
/// </summary>
public sealed class SubscriptionAdminOperatorAuditTests
{
    private static readonly Guid Tenant = Guid.NewGuid();

    [Fact]
    public async Task SuspendSubscriptionHandler_records_operator_audit()
    {
        var bus = new CapturingMessageBus();

        var result = await SuspendAsync(OfficeSubscription(), bus, OperatorStamps.Operator);

        Assert.True(result.IsSuccess, result.IsFailure ? result.Error.Code : null);
        var audit = OperatorStamps.SingleAudit(bus.Published);
        Assert.Equal(SubscriptionOperatorAudit.SubscriptionSuspended, audit.Action);
        Assert.Equal(Tenant, audit.TargetTenantId);
        Assert.Equal("Abuse of the platform terms", audit.Reason);
    }

    [Fact]
    public async Task ReactivateSubscriptionHandler_records_operator_audit()
    {
        var plan = AddOnTestCatalog.PlanWith("starter", ["customers"]);
        var subscription = AddOnTestCatalog.ActiveSubscription(Tenant, plan);
        Assert.True(subscription.SuspendForPolicyViolation("abuse", Guid.Empty, DateTime.UtcNow).IsSuccess);
        var bus = new CapturingMessageBus();

        var result = await ReactivateSubscriptionHandler.Handle(
            new ReactivateSubscriptionCommand(Tenant, OperatorStamps.OperatorId, OperatorStamps.Operator),
            new FakeSubscriptionRepo(subscription),
            new FakePlanRepo(plan),
            new FakeUnitOfWork(),
            bus,
            new FakeCorrelationContext(),
            new FakeSubscriptionAuditLogWriter(),
            NullLogger<TenantSubscription>.Instance,
            CancellationToken.None
        );

        Assert.True(result.IsSuccess, result.IsFailure ? result.Error.Code : null);
        var audit = OperatorStamps.SingleAudit(bus.Published);
        Assert.Equal(SubscriptionOperatorAudit.SubscriptionReactivated, audit.Action);
        Assert.Equal(Tenant, audit.TargetTenantId);
    }

    [Fact]
    public async Task RenewTenantSubscriptionHandler_records_operator_audit()
    {
        var bus = new CapturingMessageBus();

        var result = await RenewTenantSubscriptionHandler.Handle(
            new RenewTenantSubscriptionCommand(Tenant, OperatorStamps.OperatorId, OperatorStamps.Operator),
            new FakeSubscriptionRepo(OfficeSubscription()),
            new FakeUnitOfWork(),
            bus,
            new FakeCorrelationContext(),
            NullLogger<TenantSubscription>.Instance,
            CancellationToken.None
        );

        Assert.True(result.IsSuccess, result.IsFailure ? result.Error.Code : null);
        var audit = OperatorStamps.SingleAudit(bus.Published);
        Assert.Equal(SubscriptionOperatorAudit.SubscriptionRenewed, audit.Action);
        Assert.Equal(Tenant, audit.TargetTenantId);
    }

    [Fact]
    public async Task RecalculateEntitlementsHandler_records_operator_audit()
    {
        var plan = AddOnTestCatalog.PlanWith("starter", ["customers"]);
        var bus = new CapturingMessageBus();

        var result = await RecalculateEntitlementsHandler.Handle(
            new RecalculateEntitlementsCommand(Tenant, Operator: OperatorStamps.Operator),
            new FakeSubscriptionRepo(AddOnTestCatalog.ActiveSubscription(Tenant, plan)),
            new FakePlanRepo(plan),
            new FakeModuleRepo(AddOnTestCatalog.Modules(["customers"], ["signature"])),
            new FakeSeatRepo(),
            new FakeTenantAddOnRepo(),
            new FakeAddOnDefinitionRepository(),
            new FakeEntitlementOverrideRepo(),
            new FakeSnapshotRepo(),
            new InMemoryCapabilityAvailability(),
            new NoOpCache(),
            new FakeUnitOfWork(),
            bus,
            new FakeCorrelationContext(),
            NullLogger<TenantEntitlementSnapshot>.Instance,
            CancellationToken.None
        );

        Assert.True(result.IsSuccess, result.IsFailure ? result.Error.Code : null);
        var audit = OperatorStamps.SingleAudit(bus.Published);
        Assert.Equal(SubscriptionOperatorAudit.EntitlementsRecalculated, audit.Action);
        Assert.Equal(Tenant, audit.TargetTenantId);
    }

    // Masivo: un solo registro con el total.
    [Fact]
    public async Task RecalculateEntitlementsForPlanHandler_records_operator_audit()
    {
        var planId = Guid.NewGuid();
        var bus = new CapturingMessageBus();

        var result = await RecalculateEntitlementsForPlanHandler.Handle(
            new RecalculateEntitlementsForPlanCommand(planId, Operator: OperatorStamps.Operator),
            new RecalculateEntitlementsForPlanHandlerTests.FakeSubscriptionRepository([
                Guid.NewGuid(),
                Guid.NewGuid(),
                Guid.NewGuid(),
            ]),
            bus,
            NullLogger<RecalculateEntitlementsForPlanCommand>.Instance,
            CancellationToken.None
        );

        Assert.Equal(3, result.Value);
        var audit = OperatorStamps.SingleAudit(bus.Published);
        Assert.Equal(SubscriptionOperatorAudit.PlanEntitlementsRecalculated, audit.Action);
        Assert.Null(audit.TargetTenantId);
        Assert.Equal(3, After(audit.AfterJson).GetProperty("recalculated").GetInt32());
        Assert.Equal(planId, After(audit.AfterJson).GetProperty("planId").GetGuid());
    }

    [Fact]
    public async Task RecalculateEntitlementsForAllPlansHandler_records_operator_audit()
    {
        var bus = new CapturingMessageBus();

        var result = await RecalculateEntitlementsForAllPlansHandler.Handle(
            new RecalculateEntitlementsForAllPlansCommand(OperatorStamps.Operator),
            new InMemoryPlanRepo(
                AddOnTestCatalog.PlanWith("starter", ["customers"]),
                AddOnTestCatalog.PlanWith("pro", ["customers"])
            ),
            bus,
            CancellationToken.None
        );

        Assert.Equal(2, result.Value);
        var audit = OperatorStamps.SingleAudit(bus.Published);
        Assert.Equal(SubscriptionOperatorAudit.AllEntitlementsRecalculated, audit.Action);
        Assert.Equal(2, After(audit.AfterJson).GetProperty("recalculated").GetInt32());
    }

    [Fact]
    public async Task SetTenantEntitlementOverrideHandler_records_operator_audit()
    {
        var plan = AddOnTestCatalog.PlanWith("enterprise", ["customers"]);
        var bus = new CapturingMessageBus();

        var result = await SetTenantEntitlementOverrideHandler.Handle(
            new SetTenantEntitlementOverrideCommand(
                Tenant,
                "seats.max",
                "15",
                "Negotiated for the busy season",
                null,
                OperatorStamps.OperatorId,
                Operator: OperatorStamps.Operator
            ),
            new FakeSubscriptionRepo(AddOnTestCatalog.ActiveSubscription(Tenant, plan)),
            new FakeModuleRepo(AddOnTestCatalog.Modules(["customers"], ["signature"])),
            new FakeEntitlementOverrideRepo(),
            new FakeUnitOfWork(),
            new FakeSubscriptionAuditLogWriter(),
            new FakeCorrelationContext(),
            bus,
            NullLogger<TenantEntitlementOverride>.Instance,
            CancellationToken.None
        );

        Assert.True(result.IsSuccess, result.IsFailure ? result.Error.Code : null);
        var audit = OperatorStamps.SingleAudit(bus.Published);
        Assert.Equal(SubscriptionOperatorAudit.EntitlementOverrideSet, audit.Action);
        Assert.Equal(Tenant, audit.TargetTenantId);
        Assert.Equal("Negotiated for the busy season", audit.Reason);
        Assert.Equal("seats.max", After(audit.AfterJson).GetProperty("key").GetString());
    }

    [Fact]
    public async Task RemoveTenantEntitlementOverrideHandler_records_operator_audit()
    {
        var existing = TenantEntitlementOverride
            .Grant(
                Tenant,
                EntitlementKey.Create("seats.max").Value,
                EntitlementValueType.Int,
                "10",
                "Initial agreement",
                null,
                Guid.NewGuid(),
                DateTime.UtcNow
            )
            .Value;
        var bus = new CapturingMessageBus();

        var result = await RemoveTenantEntitlementOverrideHandler.Handle(
            new RemoveTenantEntitlementOverrideCommand(
                Tenant,
                "seats.max",
                "Deal ended with the office",
                OperatorStamps.OperatorId,
                Operator: OperatorStamps.Operator
            ),
            new FakeEntitlementOverrideRepo(existing),
            new FakeUnitOfWork(),
            new FakeSubscriptionAuditLogWriter(),
            new FakeCorrelationContext(),
            bus,
            NullLogger<TenantEntitlementOverride>.Instance,
            CancellationToken.None
        );

        Assert.True(result.IsSuccess, result.IsFailure ? result.Error.Code : null);
        var audit = OperatorStamps.SingleAudit(bus.Published);
        Assert.Equal(SubscriptionOperatorAudit.EntitlementOverrideRemoved, audit.Action);
        Assert.Equal(Tenant, audit.TargetTenantId);
        Assert.Equal("Deal ended with the office", audit.Reason);
    }

    [Fact]
    public async Task GrantSubscriptionDiscountHandler_records_operator_audit()
    {
        var bus = new CapturingMessageBus();

        var result = await GrantAsync(new FakeSubscriptionRepo(OfficeSubscription()), bus, OperatorStamps.Operator);

        Assert.True(result.IsSuccess, result.IsFailure ? result.Error.Code : null);
        var audit = OperatorStamps.SingleAudit(bus.Published);
        Assert.Equal(SubscriptionOperatorAudit.DiscountGranted, audit.Action);
        Assert.Equal(Tenant, audit.TargetTenantId);
        Assert.Equal("Retention deal for a loyal office", audit.Reason);
        Assert.Equal(2_000, After(audit.AfterJson).GetProperty("percentBasisPoints").GetInt32());
    }

    [Fact]
    public async Task EndSubscriptionDiscountHandler_records_operator_audit()
    {
        var repository = new FakeSubscriptionRepo(OfficeSubscription());
        Assert.True((await GrantAsync(repository, new CapturingMessageBus(), stamp: null)).IsSuccess);
        var bus = new CapturingMessageBus();

        var result = await EndSubscriptionDiscountHandler.Handle(
            new EndSubscriptionDiscountCommand(
                Tenant,
                "Deal finished with the office",
                OperatorStamps.OperatorId,
                OperatorStamps.Operator
            ),
            repository,
            new FakeUnitOfWork(),
            new FakeSubscriptionAuditLogWriter(),
            new FakeCorrelationContext(),
            bus,
            CancellationToken.None
        );

        Assert.True(result.IsSuccess, result.IsFailure ? result.Error.Code : null);
        var audit = OperatorStamps.SingleAudit(bus.Published);
        Assert.Equal(SubscriptionOperatorAudit.DiscountEnded, audit.Action);
        Assert.Equal(Tenant, audit.TargetTenantId);
        Assert.Equal("Deal finished with the office", audit.Reason);
    }

    [Fact]
    public async Task ReviseDefaultRateLimitHandler_records_operator_audit()
    {
        var bus = new CapturingMessageBus();

        var result = await ReviseDefaultRateLimitHandler.Handle(
            new ReviseDefaultRateLimitCommand(
                "G",
                12m,
                OperatorStamps.OperatorId,
                null,
                "Raising the default for busy offices",
                OperatorStamps.Operator
            ),
            new InMemoryRateLimitProfileRepo(RateLimitDefaultProfile.Seed(DateTime.UtcNow)),
            new InMemoryPlanRepo(),
            new InMemoryPlanRateLimitRepo(),
            new InMemoryPlanSubscriptions(),
            new FakeUnitOfWork(),
            new InMemoryCatalogAuditLog(),
            new FakeCorrelationContext(),
            bus,
            CancellationToken.None
        );

        Assert.True(result.IsSuccess, result.IsFailure ? result.Error.Code : null);
        var audit = OperatorStamps.SingleAudit(bus.Published);
        Assert.Equal(SubscriptionOperatorAudit.CatalogAction("rate_limit.default_revised"), audit.Action);
        Assert.Equal("Raising the default for busy offices", audit.Reason);
    }

    [Fact]
    public async Task UpsertPlanRateLimitHandler_records_operator_audit()
    {
        var bus = new CapturingMessageBus();
        var row = PlanRateLimit.Seed(Guid.NewGuid(), PlanCode.Create("pro").Value, RateLimitCategory.G, 5m).Value;

        var result = await UpsertPlanRateLimitHandler.Handle(
            new UpsertPlanRateLimitCommand(
                "pro",
                "G",
                6m,
                null,
                OperatorStamps.OperatorId,
                null,
                "Raising the cap for the pro plan",
                OperatorStamps.Operator
            ),
            new InMemoryPlanRateLimitRepo(row),
            new InMemoryRateLimitProfileRepo(RateLimitDefaultProfile.Seed(DateTime.UtcNow)),
            new InMemoryPlanRepo(AddOnTestCatalog.PlanWith("pro", ["customers"])),
            new InMemoryPlanSubscriptions(),
            new FakeUnitOfWork(),
            new InMemoryCatalogAuditLog(),
            new FakeCorrelationContext(),
            NullLogger<PlanRateLimit>.Instance,
            bus,
            CancellationToken.None
        );

        Assert.True(result.IsSuccess, result.IsFailure ? result.Error.Code : null);
        var audit = OperatorStamps.SingleAudit(bus.Published);
        Assert.Equal(SubscriptionOperatorAudit.CatalogAction("rate_limit.revised"), audit.Action);
        Assert.Equal("Raising the cap for the pro plan", audit.Reason);
    }

    [Fact]
    public async Task CancelPriceMigrationHandler_records_operator_audit()
    {
        var migration = PriceMigration
            .Start(
                PriceConceptKind.Seat,
                Guid.NewGuid(),
                "Standard",
                "Standard seat",
                Guid.NewGuid(),
                2,
                30,
                "Price review",
                OperatorStamps.OperatorId,
                [new PriceMigrationOfficePlan(Tenant, null)],
                DateTime.UtcNow
            )
            .Value;
        var migrations = new InMemoryPriceMigrationRepo();
        migrations.Migrations.Add(migration);
        var bus = new CapturingMessageBus();

        var result = await CancelPriceMigrationHandler.Handle(
            new CancelPriceMigrationCommand(
                migration.Id,
                "Changed our pricing plan",
                OperatorStamps.OperatorId,
                OperatorStamps.Operator
            ),
            migrations,
            new FakeUnitOfWork(),
            new InMemoryCatalogAuditLog(),
            new FakeCorrelationContext(),
            bus,
            CancellationToken.None
        );

        Assert.True(result.IsSuccess, result.IsFailure ? result.Error.Code : null);
        var audit = OperatorStamps.SingleAudit(bus.Published);
        Assert.Equal(SubscriptionOperatorAudit.CatalogAction("price_migration.cancelled"), audit.Action);
        Assert.Equal("Changed our pricing plan", audit.Reason);
    }

    [Fact]
    public async Task CancelSubscriberMigrationHandler_records_operator_audit()
    {
        var migration = SubscriberMigration
            .Start(
                Guid.NewGuid(),
                "pro",
                Guid.NewGuid(),
                2,
                SubscriberMigrationMode.AtNextRenewal,
                30,
                onlyImprovement: false,
                "Price update",
                OperatorStamps.OperatorId,
                [new SubscriberMigrationOfficePlan(Tenant, Guid.NewGuid(), null)],
                DateTime.UtcNow
            )
            .Value;
        var migrations = new InMemorySubscriberMigrationRepo();
        migrations.Migrations.Add(migration);
        var bus = new CapturingMessageBus();

        var result = await CancelSubscriberMigrationHandler.Handle(
            new CancelSubscriberMigrationCommand(
                migration.Id,
                "Plan edition was withdrawn",
                OperatorStamps.OperatorId,
                OperatorStamps.Operator
            ),
            migrations,
            new FakeUnitOfWork(),
            new InMemoryCatalogAuditLog(),
            new FakeCorrelationContext(),
            bus,
            CancellationToken.None
        );

        Assert.True(result.IsSuccess, result.IsFailure ? result.Error.Code : null);
        var audit = OperatorStamps.SingleAudit(bus.Published);
        Assert.Equal(SubscriptionOperatorAudit.CatalogAction("subscriber_migration.cancelled"), audit.Action);
        Assert.Equal("Plan edition was withdrawn", audit.Reason);
    }

    // Lecturas sensibles: se guardan por outbox y se marcan como lectura.
    [Fact]
    public async Task GetOverridesWithoutExpiryHandler_records_operator_audit()
    {
        var unitOfWork = new FakeUnitOfWork();
        var bus = new CapturingMessageBus();

        var result = await GetOverridesWithoutExpiryHandler.Handle(
            new GetOverridesWithoutExpiryQuery(50, OperatorStamps.Operator),
            new NoOverridesAcrossTenants(),
            unitOfWork,
            bus,
            CancellationToken.None
        );

        Assert.True(result.IsSuccess);
        var audit = OperatorStamps.SingleAudit(bus.Published);
        Assert.Equal(SubscriptionOperatorAudit.OverridesViewed, audit.Action);
        Assert.True(audit.IsSensitiveRead);
        Assert.Null(audit.TargetTenantId);
        Assert.Equal(50, After(audit.AfterJson).GetProperty("take").GetInt32());
        Assert.Equal(1, unitOfWork.SaveChangesCallCount);
    }

    [Fact]
    public async Task GetEffectiveConfigurationHandler_records_operator_audit()
    {
        var bus = new CapturingMessageBus();
        var unitOfWork = new FakeUnitOfWork();

        var result = await EffectiveConfigurationAsync(unitOfWork, bus, OperatorStamps.Operator);

        Assert.True(result.IsSuccess, result.IsFailure ? result.Error.Code : null);
        var audit = OperatorStamps.SingleAudit(bus.Published);
        Assert.Equal(SubscriptionOperatorAudit.EffectiveConfigurationViewed, audit.Action);
        Assert.True(audit.IsSensitiveRead);
        Assert.Equal(result.Value.TenantId, audit.TargetTenantId);
        Assert.Equal(1, unitOfWork.SaveChangesCallCount);
    }

    [Fact]
    public async Task Handlers_without_stamp_records_nothing()
    {
        var bus = new CapturingMessageBus();
        var unitOfWork = new FakeUnitOfWork();

        var suspended = await SuspendAsync(OfficeSubscription(), bus, stamp: null);
        var viewed = await EffectiveConfigurationAsync(unitOfWork, bus, stamp: null);

        Assert.True(suspended.IsSuccess);
        Assert.True(viewed.IsSuccess);
        OperatorStamps.NoAudit(bus.Published);
        Assert.Equal(0, unitOfWork.SaveChangesCallCount);
    }

    private static TenantSubscription OfficeSubscription() =>
        AddOnTestCatalog.ActiveSubscription(Tenant, AddOnTestCatalog.PlanWith("starter", ["customers"]));

    private static Task<BuildingBlocks.Results.Result> SuspendAsync(
        TenantSubscription subscription,
        CapturingMessageBus bus,
        BuildingBlocks.Messaging.PlatformIntegrationEvents.PlatformOperatorStamp? stamp
    ) =>
        SuspendSubscriptionHandler.Handle(
            new SuspendSubscriptionCommand(Tenant, "Abuse of the platform terms", OperatorStamps.OperatorId, stamp),
            new FakeSubscriptionRepo(subscription),
            new FakeUnitOfWork(),
            bus,
            new FakeCorrelationContext(),
            new FakeSubscriptionAuditLogWriter(),
            NullLogger<TenantSubscription>.Instance,
            CancellationToken.None
        );

    private static Task<BuildingBlocks.Results.Result<SubscriptionDiscountView>> GrantAsync(
        FakeSubscriptionRepo repository,
        CapturingMessageBus bus,
        BuildingBlocks.Messaging.PlatformIntegrationEvents.PlatformOperatorStamp? stamp
    ) =>
        GrantSubscriptionDiscountHandler.Handle(
            new GrantSubscriptionDiscountCommand(
                Tenant,
                2_000,
                null,
                null,
                DiscountDuration.Forever,
                null,
                DiscountAppliesTo.Base,
                "Retention deal for a loyal office",
                false,
                OperatorStamps.OperatorId,
                Operator: stamp
            ),
            repository,
            new InMemoryCommercialSettings(PlatformCommercialSettings.Seed(DateTime.UtcNow)),
            new InMemoryPlanRepo(),
            new FakeUnitOfWork(),
            new FakeSubscriptionAuditLogWriter(),
            new FakeCorrelationContext(),
            bus,
            CancellationToken.None
        );

    private static Task<BuildingBlocks.Results.Result<EffectiveConfigurationResponse>> EffectiveConfigurationAsync(
        FakeUnitOfWork unitOfWork,
        CapturingMessageBus bus,
        BuildingBlocks.Messaging.PlatformIntegrationEvents.PlatformOperatorStamp? stamp
    )
    {
        var plan = CommercialCatalogFixture.Plan("enterprise");
        var office = CommercialCatalogFixture.ActiveOn(plan);
        return GetEffectiveConfigurationHandler.Handle(
            new GetEffectiveConfigurationQuery(office.TenantId, stamp),
            new FakeSubscriptionRepo(office),
            new InMemoryPlanRepo(plan),
            new FakeModuleRepo(CommercialCatalogFixture.Modules()),
            new FakeSeatRepo(),
            new FakeTenantAddOnRepo(),
            new FakeAddOnDefinitionRepository(),
            new FakeEntitlementOverrideRepo(),
            new FakeSnapshotRepo(),
            new InMemoryCapabilityAvailability(),
            new InMemoryQuotaModes(),
            unitOfWork,
            bus,
            CancellationToken.None
        );
    }

    private static JsonElement After(string? json) => JsonDocument.Parse(json!).RootElement;

    private sealed class NoOverridesAcrossTenants : IEntitlementOverridesAcrossTenants
    {
        public Task<IReadOnlyList<TenantEntitlementOverride>> ListWithoutExpiryAsync(
            int take,
            CancellationToken ct = default
        ) => Task.FromResult<IReadOnlyList<TenantEntitlementOverride>>([]);
    }

    private sealed class NoOpCache : ICacheService
    {
        public Task<T?> GetAsync<T>(string key, CancellationToken ct = default) => Task.FromResult(default(T));

        public Task SetAsync<T>(string key, T value, TimeSpan? ttl = null, CancellationToken ct = default) =>
            Task.CompletedTask;

        public Task RemoveAsync(string key, CancellationToken ct = default) => Task.CompletedTask;

        public Task<T> GetOrCreateAsync<T>(
            string key,
            Func<CancellationToken, Task<T>> factory,
            TimeSpan? ttl = null,
            CancellationToken ct = default
        ) => factory(ct);
    }
}
