using BuildingBlocks.Messaging.PlatformIntegrationEvents;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using TaxVision.Subscription.Application.Abstractions;
using TaxVision.Subscription.Application.Catalog.Confirmation;
using TaxVision.Subscription.Application.Plans.Commands.CreateDraftVersion;
using TaxVision.Subscription.Application.Plans.Commands.CreatePlan;
using TaxVision.Subscription.Application.Plans.Commands.DeprecatePlan;
using TaxVision.Subscription.Application.Plans.Commands.PlanSales;
using TaxVision.Subscription.Application.Plans.Commands.PublishDraftVersion;
using TaxVision.Subscription.Application.Plans.Commands.ReplaceDraftVersion;
using TaxVision.Subscription.Application.Plans.Commands.SetPlanModules;
using TaxVision.Subscription.Application.Plans.Commands.SetPlanPrices;
using TaxVision.Subscription.Application.Plans.Commands.UpdatePlanMetadata;
using TaxVision.Subscription.Application.Platform;
using TaxVision.Subscription.Application.Subscriptions.IntegrationEvents;
using TaxVision.Subscription.Domain.Plans;
using TaxVision.Subscription.Domain.ValueObjects;
using TaxVision.Subscription.Tests.TestDoubles;
using Xunit;

namespace TaxVision.Subscription.Tests.Application;

/// <summary>V2-F2-L05: los cambios de planes de un operador quedan en la auditoría de plataforma (solo un resumen).</summary>
public sealed class PlanCatalogOperatorAuditTests
{
    private static readonly Guid Actor = OperatorStamps.OperatorId;
    private static readonly IOptions<SubscriptionOptions> Trial = Options.Create(
        new SubscriptionOptions { DefaultPlanCode = "enterprise" }
    );

    [Fact]
    public async Task CreatePlan_records_operator_audit()
    {
        var bus = new CapturingMessageBus();

        var result = await CreatePlanHandler.Handle(
            new CreatePlanCommand("growth", "Growth", "Growth plan", "Starter", ["Monthly"], 14, Actor, Operator),
            new AddingPlanRepo(),
            new FakeUnitOfWork(),
            new InMemoryCatalogAuditLog(),
            new FakeCorrelationContext(),
            bus,
            NullLogger<SubscriptionPlan>.Instance,
            CancellationToken.None
        );

        Assert.True(result.IsSuccess, result.IsFailure ? result.Error.Code : null);
        AssertAudit(bus, "plan.created", result.Value.PlanId);
    }

    [Fact]
    public async Task UpdatePlanMetadata_records_operator_audit()
    {
        var plan = PlanTestData.PublishedPlan("pro");
        var bus = new CapturingMessageBus();

        var result = await UpdatePlanMetadataHandler.Handle(
            new UpdatePlanMetadataCommand(plan.Id, "Pro Plus", "Better", Actor, Operator),
            new InMemoryPlanRepo(plan),
            new FakeUnitOfWork(),
            new InMemoryCatalogAuditLog(),
            new FakeCorrelationContext(),
            bus,
            CancellationToken.None
        );

        Assert.True(result.IsSuccess, result.IsFailure ? result.Error.Code : null);
        AssertAudit(bus, "plan.metadata", plan.Id);
    }

    [Fact]
    public async Task SetPlanModules_records_operator_audit()
    {
        var plan = AddOnTestCatalog.PlanWith("growth", ["customers"]);
        var bus = new CapturingMessageBus();

        var result = await SetPlanModulesHandler.Handle(
            new SetPlanModulesCommand(plan.Id, ["tasks"], Actor, Operator: Operator),
            new InMemoryPlanRepo(plan),
            new FakeModuleRepo(AddOnTestCatalog.Modules(["customers"], ["tasks"])),
            new FakeUnitOfWork(),
            new InMemoryCatalogAuditLog(),
            new FakeCorrelationContext(),
            bus,
            NullLogger<SubscriptionPlan>.Instance,
            CancellationToken.None
        );

        Assert.True(result.IsSuccess, result.IsFailure ? result.Error.Code : null);
        AssertAudit(bus, "plan.modules", plan.Id);
    }

    [Fact]
    public async Task ReplaceDraftVersion_records_operator_audit()
    {
        var plan = AddOnTestCatalog.PlanWith("growth", ["customers"]);
        var draft = plan.OpenDraft(14, [], Guid.Empty, DateTime.UtcNow).Value;
        var bus = new CapturingMessageBus();

        var result = await ReplaceDraftVersionHandler.Handle(
            new ReplaceDraftVersionCommand(
                plan.Id,
                draft.Id,
                [],
                [],
                [new DraftEntitlementInput("seats.max", "Int", "500", "Seats")],
                [new DraftPriceTierInput("Monthly", 1, null, 49m, "USD")],
                14,
                ["Monthly"],
                Actor,
                Operator
            ),
            new InMemoryPlanRepo(plan),
            new FakeModuleRepo(AddOnTestCatalog.Modules(["customers"])),
            new FakeUnitOfWork(),
            new InMemoryCatalogAuditLog(),
            new FakeCorrelationContext(),
            NullLogger<SubscriptionPlan>.Instance,
            bus,
            CancellationToken.None
        );

        Assert.True(result.IsSuccess, result.IsFailure ? result.Error.Code : null);
        AssertAudit(bus, "plan.draft_replaced", plan.Id);
    }

    [Fact]
    public async Task CreateDraftVersion_records_operator_audit()
    {
        var plan = PlanTestData.PublishedPlan("pro");
        var bus = new CapturingMessageBus();

        var result = await CreateDraftVersionHandler.Handle(
            new CreateDraftVersionCommand(plan.Id, 14, ["Monthly"], Actor, Operator),
            new InMemoryPlanRepo(plan),
            new FakeUnitOfWork(),
            new InMemoryCatalogAuditLog(),
            new FakeCorrelationContext(),
            bus,
            CancellationToken.None
        );

        Assert.True(result.IsSuccess, result.IsFailure ? result.Error.Code : null);
        AssertAudit(bus, "plan.draft_created", plan.Id);
    }

    [Fact]
    public async Task PublishDraftVersion_records_operator_audit()
    {
        var plan = PlanTestData.PublishedPlan("pro");
        var draft = plan.OpenDraft(14, [], Guid.Empty, DateTime.UtcNow).Value;
        var bus = new CapturingMessageBus();
        var previewer = new PublishVersionPreviewer(
            new InMemoryPlanRepo(plan),
            new FakeModuleRepo(),
            new InMemoryPlanSubscriptions(),
            new FakeTenantUsageSummaryRepository()
        );
        var token = (await previewer.PreviewAsync(plan.Id, draft.Id, DateTime.UtcNow, CancellationToken.None))
            .Value
            .PreviewToken;

        var result = await PublishDraftVersionHandler.Handle(
            new PublishDraftVersionCommand(plan.Id, draft.Id, Actor, Operator, token),
            new InMemoryPlanRepo(plan),
            previewer,
            new FakeUnitOfWork(),
            new InMemoryCatalogAuditLog(),
            new FakeCorrelationContext(),
            bus,
            NullLogger<SubscriptionPlan>.Instance,
            CancellationToken.None
        );

        Assert.True(result.IsSuccess, result.IsFailure ? result.Error.Code : null);
        AssertAudit(bus, "plan.version_published", plan.Id);
    }

    [Fact]
    public async Task DeprecatePlan_records_operator_audit()
    {
        var (pro, enterprise) = (OnSale("pro"), OnSale("enterprise"));
        var token = await PreviewTokenAsync(pro, PlanOperation.Deprecate, pro, enterprise);
        var bus = new CapturingMessageBus();

        var result = await DeprecatePlanHandler.Handle(
            new DeprecatePlanCommand(pro.Id, Actor, token, "End of life for this plan", Operator),
            new InMemoryPlanRepo(pro, enterprise),
            new InMemoryPlanSubscriptions(),
            new FakeUnitOfWork(),
            bus,
            Trial,
            new InMemoryCatalogAuditLog(),
            new FakeCorrelationContext(),
            CancellationToken.None
        );

        Assert.True(result.IsSuccess, result.IsFailure ? result.Error.Code : null);
        AssertAudit(bus, "plan.deprecated", pro.Id, "End of life for this plan");
    }

    [Fact]
    public async Task ArchivePlan_records_operator_audit()
    {
        var (pro, enterprise) = (OnSale("pro"), OnSale("enterprise"));
        pro.Deprecate(Actor, DateTime.UtcNow);
        var token = await PreviewTokenAsync(pro, PlanOperation.Archive, pro, enterprise);
        var bus = new CapturingMessageBus();

        var result = await ArchivePlanHandler.Handle(
            new ArchivePlanCommand(pro.Id, Actor, token, "No offices left on this plan", Operator),
            new InMemoryPlanRepo(pro, enterprise),
            new InMemoryPlanSubscriptions(),
            new FakeUnitOfWork(),
            bus,
            Trial,
            new InMemoryCatalogAuditLog(),
            new FakeCorrelationContext(),
            CancellationToken.None
        );

        Assert.True(result.IsSuccess, result.IsFailure ? result.Error.Code : null);
        AssertAudit(bus, "plan.archived", pro.Id, "No offices left on this plan");
    }

    [Fact]
    public async Task PutPlanOnSale_records_operator_audit()
    {
        var plan = PlanTestData.PublishedPlan("pro");
        var bus = new CapturingMessageBus();

        var result = await PutPlanOnSaleHandler.Handle(
            new PutPlanOnSaleCommand(plan.Id, Actor, Operator),
            new InMemoryPlanRepo(plan),
            new FakeUnitOfWork(),
            new InMemoryCatalogAuditLog(),
            new FakeCorrelationContext(),
            bus,
            CancellationToken.None
        );

        Assert.True(result.IsSuccess, result.IsFailure ? result.Error.Code : null);
        AssertAudit(bus, "plan.put_on_sale", plan.Id);
    }

    [Fact]
    public async Task WithdrawPlanFromSale_records_operator_audit()
    {
        var (pro, enterprise) = (OnSale("pro"), OnSale("enterprise"));
        var token = await PreviewTokenAsync(pro, PlanOperation.WithdrawFromSale, pro, enterprise);
        var bus = new CapturingMessageBus();

        var result = await WithdrawPlanFromSaleHandler.Handle(
            new WithdrawPlanFromSaleCommand(pro.Id, Actor, token, "Retiring this plan from the catalog", Operator),
            new InMemoryPlanRepo(pro, enterprise),
            new InMemoryPlanSubscriptions(),
            new FakeUnitOfWork(),
            Trial,
            new InMemoryCatalogAuditLog(),
            new FakeCorrelationContext(),
            bus,
            CancellationToken.None
        );

        Assert.True(result.IsSuccess, result.IsFailure ? result.Error.Code : null);
        AssertAudit(bus, "plan.withdrawn_from_sale", pro.Id, "Retiring this plan from the catalog");
    }

    [Fact]
    public async Task SetPlanSalesRank_records_operator_audit()
    {
        var plan = OnSale("pro");
        var bus = new CapturingMessageBus();

        var result = await SetPlanSalesRankHandler.Handle(
            new SetPlanSalesRankCommand(plan.Id, 5, Actor, Operator),
            new InMemoryPlanRepo(plan),
            new FakeUnitOfWork(),
            new InMemoryCatalogAuditLog(),
            new FakeCorrelationContext(),
            bus,
            CancellationToken.None
        );

        Assert.True(result.IsSuccess, result.IsFailure ? result.Error.Code : null);
        AssertAudit(bus, "plan.rank", plan.Id);
    }

    [Fact]
    public async Task SetPlanFeatured_records_operator_audit()
    {
        var plan = OnSale("pro");
        var bus = new CapturingMessageBus();

        var result = await SetPlanFeaturedHandler.Handle(
            new SetPlanFeaturedCommand(plan.Id, true, Actor, Operator),
            new InMemoryPlanRepo(plan),
            new FakeUnitOfWork(),
            new InMemoryCatalogAuditLog(),
            new FakeCorrelationContext(),
            bus,
            CancellationToken.None
        );

        Assert.True(result.IsSuccess, result.IsFailure ? result.Error.Code : null);
        AssertAudit(bus, "plan.featured", plan.Id);
    }

    [Fact]
    public async Task SetPlanPrices_records_operator_audit()
    {
        var plan = MonthlyAndYearlyPlan("pro");
        var bus = new CapturingMessageBus();

        var result = await SetPlanPricesHandler.Handle(
            new SetPlanPricesCommand(plan.Id, 59m, 590m, Actor, "Repricing for the 2027 season", Operator),
            new InMemoryPlanRepo(plan),
            new FakeUnitOfWork(),
            new InMemoryCatalogAuditLog(),
            new FakeCorrelationContext(),
            bus,
            CancellationToken.None
        );

        Assert.True(result.IsSuccess, result.IsFailure ? result.Error.Code : null);
        AssertAudit(bus, "plan.prices", plan.Id, "Repricing for the 2027 season");
    }

    [Fact]
    public async Task PutPlanOnSale_without_stamp_records_nothing()
    {
        var plan = PlanTestData.PublishedPlan("pro");
        var bus = new CapturingMessageBus();

        var result = await PutPlanOnSaleHandler.Handle(
            new PutPlanOnSaleCommand(plan.Id, Actor),
            new InMemoryPlanRepo(plan),
            new FakeUnitOfWork(),
            new InMemoryCatalogAuditLog(),
            new FakeCorrelationContext(),
            bus,
            CancellationToken.None
        );

        Assert.True(result.IsSuccess, result.IsFailure ? result.Error.Code : null);
        OperatorStamps.NoAudit(bus.Published);
    }

    // Un pedido repetido no cambia nada: tampoco deja registro del operador.
    [Fact]
    public async Task SetPlanSalesRank_same_rank_records_nothing()
    {
        var plan = OnSale("pro");
        var bus = new CapturingMessageBus();

        await SetPlanSalesRankHandler.Handle(
            new SetPlanSalesRankCommand(plan.Id, plan.SalesRank.Value, Actor, Operator),
            new InMemoryPlanRepo(plan),
            new FakeUnitOfWork(),
            new InMemoryCatalogAuditLog(),
            new FakeCorrelationContext(),
            bus,
            CancellationToken.None
        );

        OperatorStamps.NoAudit(bus.Published);
    }

    private static PlatformOperatorStamp Operator => OperatorStamps.Operator;

    private static void AssertAudit(CapturingMessageBus bus, string catalogAction, Guid planId, string? reason = null)
    {
        var audit = OperatorStamps.SingleAudit(bus.Published);
        Assert.Equal(SubscriptionOperatorAudit.CatalogAction(catalogAction), audit.Action);
        Assert.Equal("Plan", audit.ResourceType);
        Assert.Equal(planId.ToString(), audit.ResourceId);
        Assert.Equal(OperatorStamps.OperatorId, audit.OperatorUserId);
        if (reason is not null)
            Assert.Equal(reason, audit.Reason);
    }

    private static async Task<string> PreviewTokenAsync(
        SubscriptionPlan plan,
        PlanOperation operation,
        params SubscriptionPlan[] catalog
    )
    {
        var preview = await PreviewPlanOperationHandler.Handle(
            new PreviewPlanOperationQuery(plan.Id, operation),
            new InMemoryPlanRepo(catalog),
            new InMemoryPlanSubscriptions(),
            Trial,
            CancellationToken.None
        );
        Assert.True(preview.IsSuccess, preview.IsFailure ? preview.Error.Code : null);
        return preview.Value.ConfirmationToken;
    }

    // Como el plan de CatalogHandlersAuditTests: ciclos mensual y anual para poder cambiar los dos precios.
    private static SubscriptionPlan MonthlyAndYearlyPlan(string code)
    {
        var nowUtc = DateTime.UtcNow;
        var plan = SubscriptionPlan
            .Create(PlanCode.Create(code).Value, code, $"{code} plan", PlanTier.Pro, Actor, nowUtc)
            .Value;
        var version = SubscriptionPlanVersion.Create(plan.Id, 1, 14, [BillingCycle.Monthly, BillingCycle.Yearly]).Value;
        PlanTestData.EnsurePublishableFeature(version);
        PlanTestData.EnsurePublishablePrice(version);
        plan.AddVersion(version, Actor, nowUtc);
        plan.PublishVersion(version.Id, nowUtc, Actor, nowUtc);
        return plan;
    }

    private static SubscriptionPlan OnSale(string code)
    {
        var plan = PlanTestData.PublishedPlan(code);
        plan.PutOnSale(Actor, DateTime.UtcNow);
        plan.ClearDomainEvents();
        return plan;
    }

    /// <summary>Repositorio que acepta el alta de un plan nuevo.</summary>
    private sealed class AddingPlanRepo : IPlanRepository
    {
        public Task<IReadOnlyList<SubscriptionPlan>> GetPublishedAsync(CancellationToken ct = default) =>
            throw new NotSupportedException();

        public Task<IReadOnlyList<SubscriptionPlan>> GetOnSaleAsync(CancellationToken ct = default) =>
            throw new NotSupportedException();

        public Task<IReadOnlyList<SubscriptionPlan>> GetAllAsync(CancellationToken ct = default) =>
            throw new NotSupportedException();

        public Task<SubscriptionPlan?> GetByCodeAsync(string code, CancellationToken ct = default) =>
            Task.FromResult<SubscriptionPlan?>(null);

        public Task<SubscriptionPlan?> GetByIdAsync(Guid planId, CancellationToken ct = default) =>
            Task.FromResult<SubscriptionPlan?>(null);

        public Task<SubscriptionPlan?> GetByIdForUpdateAsync(Guid planId, CancellationToken ct = default) =>
            Task.FromResult<SubscriptionPlan?>(null);

        public Task AddAsync(SubscriptionPlan plan, CancellationToken ct = default) => Task.CompletedTask;

        public Task<bool> ExistsByCodeAsync(string code, CancellationToken ct = default) => Task.FromResult(false);
    }
}
