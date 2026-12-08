using Microsoft.Extensions.Logging.Abstractions;
using TaxVision.Subscription.Application.AddOns.Commands.CreateFeatureAddOn;
using TaxVision.Subscription.Application.AddOns.Commands.CreateQuotaAddOn;
using TaxVision.Subscription.Application.AddOns.Commands.PublishAddOn;
using TaxVision.Subscription.Application.AddOns.Commands.RenewAddOn;
using TaxVision.Subscription.Application.AddOns.Commands.ReturnAddOnToSale;
using TaxVision.Subscription.Application.AddOns.Commands.SetAddOnPrices;
using TaxVision.Subscription.Application.AddOns.Commands.UpdateAddOnDraft;
using TaxVision.Subscription.Application.AddOns.Commands.WithdrawAddOn;
using TaxVision.Subscription.Application.Catalog.Commands.CreateModule;
using TaxVision.Subscription.Application.Catalog.Commands.SetCatalogLabels;
using TaxVision.Subscription.Application.Catalog.Commands.UpdateModule;
using TaxVision.Subscription.Application.Platform;
using TaxVision.Subscription.Application.Seats.Commands.RenewSeat;
using TaxVision.Subscription.Domain.AddOns;
using TaxVision.Subscription.Domain.Catalog;
using TaxVision.Subscription.Domain.Seats;
using TaxVision.Subscription.Domain.ValueObjects;
using TaxVision.Subscription.Tests.TestDoubles;
using Xunit;

namespace TaxVision.Subscription.Tests.Application;

/// <summary>
/// V2-F2-L05: los cambios de add-ons, módulos, textos y las renovaciones de soporte quedan en la auditoría de
/// plataforma cuando los hace un operador (resumen; el detalle sigue en el catálogo).
/// </summary>
public sealed class AddOnCatalogOperatorAuditTests
{
    private const string Reason = "Approved for the 2027 season";

    [Fact]
    public async Task CreateQuotaAddOnHandler_records_operator_audit()
    {
        var bus = new CapturingMessageBus();

        var result = await CreateQuotaAddOnHandler.Handle(
            QuotaCommand() with
            {
                Operator = OperatorStamps.Operator,
            },
            new FakeAddOnDefinitionRepository(),
            new FakeUnitOfWork(),
            new InMemoryCatalogAuditLog(),
            new FakeCorrelationContext(),
            bus,
            CancellationToken.None
        );

        Assert.True(result.IsSuccess, result.IsFailure ? result.Error.Code : null);
        var audit = OperatorStamps.SingleAudit(bus.Published);
        Assert.Equal(SubscriptionOperatorAudit.CatalogAction("addon.created"), audit.Action);
        Assert.Equal(("AddOn", result.Value.ToString()), (audit.ResourceType, audit.ResourceId));
        Assert.Contains("addon.calls.minutes_300", audit.AfterJson);
    }

    [Fact]
    public async Task CreateFeatureAddOnHandler_records_operator_audit()
    {
        var bus = new CapturingMessageBus();

        var result = await CreateFeatureAddOnHandler.Handle(
            new CreateFeatureAddOnCommand(
                "addon.drive.test",
                "feature.external_drive",
                "External Drive",
                "Copies to your cloud.",
                "Nube externa",
                "Copias a tu nube.",
                9m,
                90m,
                MutexGroup: null,
                ActorUserId: OperatorStamps.OperatorId,
                Operator: OperatorStamps.Operator
            ),
            new FakeAddOnDefinitionRepository(),
            new FakeUnitOfWork(),
            new InMemoryCatalogAuditLog(),
            new FakeCorrelationContext(),
            bus,
            CancellationToken.None
        );

        Assert.True(result.IsSuccess, result.IsFailure ? result.Error.Code : null);
        var audit = OperatorStamps.SingleAudit(bus.Published);
        Assert.Equal(SubscriptionOperatorAudit.CatalogAction("addon.created"), audit.Action);
        Assert.Equal(("AddOn", result.Value.ToString()), (audit.ResourceType, audit.ResourceId));
    }

    [Fact]
    public async Task UpdateAddOnDraftHandler_records_operator_audit()
    {
        var addOns = new FakeAddOnDefinitionRepository();
        var created = await CreateQuotaAddOnHandler.Handle(
            QuotaCommand(),
            addOns,
            new FakeUnitOfWork(),
            new InMemoryCatalogAuditLog(),
            new FakeCorrelationContext(),
            new CapturingMessageBus(),
            CancellationToken.None
        );
        var bus = new CapturingMessageBus();

        var result = await UpdateAddOnDraftHandler.Handle(
            new UpdateAddOnDraftCommand(
                created.Value,
                true,
                5,
                null,
                ["module.meetings"],
                null,
                "calls",
                7,
                null,
                "500",
                OperatorStamps.OperatorId,
                OperatorStamps.Operator
            ),
            addOns,
            new FakeUnitOfWork(),
            new InMemoryCatalogAuditLog(),
            new FakeCorrelationContext(),
            bus,
            CancellationToken.None
        );

        Assert.True(result.IsSuccess, result.IsFailure ? result.Error.Code : null);
        var audit = OperatorStamps.SingleAudit(bus.Published);
        Assert.Equal(SubscriptionOperatorAudit.CatalogAction("addon.draft_updated"), audit.Action);
        Assert.Equal(created.Value.ToString(), audit.ResourceId);
    }

    [Fact]
    public async Task PublishAddOnHandler_records_operator_audit()
    {
        var draft = CommercialAddOnCatalog
            .All.Single(item => item.Code == CommercialAddOnCatalog.ExternalDrive)
            .BuildDraft(DateTime.UtcNow)
            .Value;
        var bus = new CapturingMessageBus();

        var result = await PublishAddOnHandler.Handle(
            new PublishAddOnCommand(draft.Id, Reason, OperatorStamps.OperatorId, OperatorStamps.Operator),
            new FakeAddOnDefinitionRepository(draft),
            new InMemoryQuotaModes(),
            new FakeUnitOfWork(),
            new InMemoryCatalogAuditLog(),
            new FakeCorrelationContext(),
            bus,
            CancellationToken.None
        );

        Assert.True(result.IsSuccess, result.IsFailure ? result.Error.Code : null);
        var audit = OperatorStamps.SingleAudit(bus.Published);
        Assert.Equal(SubscriptionOperatorAudit.CatalogAction("addon.published"), audit.Action);
        Assert.Equal(draft.Id.ToString(), audit.ResourceId);
        Assert.Equal(Reason, audit.Reason);
    }

    [Fact]
    public async Task WithdrawAddOnHandler_records_operator_audit()
    {
        var published = CommercialCatalogFixture.Published(CommercialAddOnCatalog.ExternalDrive);
        var bus = new CapturingMessageBus();

        var result = await WithdrawAddOnHandler.Handle(
            new WithdrawAddOnCommand(published.Id, Reason, OperatorStamps.OperatorId, OperatorStamps.Operator),
            new FakeAddOnDefinitionRepository(published),
            new FakeUnitOfWork(),
            new InMemoryCatalogAuditLog(),
            new FakeCorrelationContext(),
            bus,
            CancellationToken.None
        );

        Assert.True(result.IsSuccess, result.IsFailure ? result.Error.Code : null);
        var audit = OperatorStamps.SingleAudit(bus.Published);
        Assert.Equal(SubscriptionOperatorAudit.CatalogAction("addon.withdrawn"), audit.Action);
        Assert.Equal(published.Id.ToString(), audit.ResourceId);
        Assert.Equal(Reason, audit.Reason);
    }

    [Fact]
    public async Task ReturnAddOnToSaleHandler_records_operator_audit()
    {
        var withdrawn = CommercialCatalogFixture.Published(CommercialAddOnCatalog.ExternalDrive);
        Assert.True(withdrawn.Deprecate(OperatorStamps.OperatorId, DateTime.UtcNow).IsSuccess);
        var bus = new CapturingMessageBus();

        var result = await ReturnAddOnToSaleHandler.Handle(
            new ReturnAddOnToSaleCommand(withdrawn.Id, Reason, OperatorStamps.OperatorId, OperatorStamps.Operator),
            new FakeAddOnDefinitionRepository(withdrawn),
            new InMemoryQuotaModes(),
            new FakeUnitOfWork(),
            new InMemoryCatalogAuditLog(),
            new FakeCorrelationContext(),
            bus,
            CancellationToken.None
        );

        Assert.True(result.IsSuccess, result.IsFailure ? result.Error.Code : null);
        var audit = OperatorStamps.SingleAudit(bus.Published);
        Assert.Equal(SubscriptionOperatorAudit.CatalogAction("addon.returned_to_sale"), audit.Action);
        Assert.Equal(withdrawn.Id.ToString(), audit.ResourceId);
        Assert.Equal(Reason, audit.Reason);
    }

    [Fact]
    public async Task SetAddOnPricesHandler_records_operator_audit()
    {
        var addOn = AddOnTestCatalog.QuotaAddOn("test.pack");
        var bus = new CapturingMessageBus();

        var result = await SetAddOnPricesHandler.Handle(
            new SetAddOnPricesCommand(addOn.Id, 7m, 70m, OperatorStamps.OperatorId, Reason, OperatorStamps.Operator),
            new FakeAddOnDefinitionRepository(addOn),
            new FakeUnitOfWork(),
            new InMemoryCatalogAuditLog(),
            new FakeCorrelationContext(),
            bus,
            CancellationToken.None
        );

        Assert.True(result.IsSuccess, result.IsFailure ? result.Error.Code : null);
        var audit = OperatorStamps.SingleAudit(bus.Published);
        Assert.Equal(SubscriptionOperatorAudit.CatalogAction("addon.prices"), audit.Action);
        Assert.Equal(addOn.Id.ToString(), audit.ResourceId);
        Assert.Equal(Reason, audit.Reason);
    }

    [Fact]
    public async Task RenewAddOnHandler_records_operator_audit()
    {
        var tenantId = Guid.NewGuid();
        var nowUtc = DateTime.UtcNow;
        var definition = CommercialCatalogFixture.Published(CommercialAddOnCatalog.ExternalDrive);
        var owned = PricedHoldings.AddOn(definition, 9m, BillingCycle.Monthly, nowUtc, tenantId);
        var plan = TestSubscriptions.Active(tenantId, nowUtc.AddDays(-15), nowUtc.AddDays(15));
        var bus = new CapturingMessageBus();

        var result = await RenewAddOnHandler.Handle(
            new RenewAddOnCommand(tenantId, owned.Id, OperatorStamps.OperatorId, OperatorStamps.Operator),
            new FakeTenantAddOnRepo([owned]),
            new FakeSubscriptionRepo(plan),
            new FakeUnitOfWork(),
            bus,
            NullLogger<TenantAddOn>.Instance,
            CancellationToken.None
        );

        Assert.True(result.IsSuccess, result.IsFailure ? result.Error.Code : null);
        var audit = OperatorStamps.SingleAudit(bus.Published);
        Assert.Equal(SubscriptionOperatorAudit.AddOnRenewed, audit.Action);
        Assert.Equal(owned.Id.ToString(), audit.ResourceId);
        Assert.Equal(tenantId, audit.TargetTenantId);
    }

    [Fact]
    public async Task SetCatalogLabelsHandler_records_operator_audit()
    {
        var module = Module.Create("wallet", "Wallet", "Wallet module").Value;
        var bus = new CapturingMessageBus();

        var result = await SetCatalogLabelsHandler.Handle(
            new SetCatalogLabelsCommand(
                CatalogLabelTarget.Module,
                "wallet",
                "Wallet",
                "Office wallet",
                "Billetera",
                "Billetera de la oficina",
                OperatorStamps.OperatorId,
                OperatorStamps.Operator
            ),
            new InMemoryPlanRepo(),
            new FakeModuleRepo(module),
            new FakeAddOnDefinitionRepository(),
            new FakeUnitOfWork(),
            new InMemoryCatalogAuditLog(),
            new FakeCorrelationContext(),
            bus,
            CancellationToken.None
        );

        Assert.True(result.IsSuccess, result.IsFailure ? result.Error.Code : null);
        var audit = OperatorStamps.SingleAudit(bus.Published);
        Assert.Equal(SubscriptionOperatorAudit.CatalogAction("catalog.labels"), audit.Action);
        Assert.Equal(("Module", module.Id.ToString()), (audit.ResourceType, audit.ResourceId));
    }

    [Fact]
    public async Task CreateModuleHandler_records_operator_audit()
    {
        var modules = new FakeModuleRepo();
        var bus = new CapturingMessageBus();

        var result = await CreateModuleHandler.Handle(
            ModuleCommand() with
            {
                Operator = OperatorStamps.Operator,
            },
            modules,
            new NoOpModuleEditSerializer(),
            new FakeUnitOfWork(),
            new InMemoryCatalogAuditLog(),
            bus,
            new FakeCorrelationContext(),
            CancellationToken.None
        );

        Assert.True(result.IsSuccess, result.IsFailure ? result.Error.Code : null);
        var audit = OperatorStamps.SingleAudit(bus.Published);
        Assert.Equal(SubscriptionOperatorAudit.CatalogAction("module.created"), audit.Action);
        Assert.Equal(("Module", result.Value.ToString()), (audit.ResourceType, audit.ResourceId));
        Assert.Contains("wallet", audit.AfterJson);
    }

    [Fact]
    public async Task CreateModuleHandler_without_stamp_records_nothing()
    {
        var bus = new CapturingMessageBus();

        var result = await CreateModuleHandler.Handle(
            ModuleCommand(),
            new FakeModuleRepo(),
            new NoOpModuleEditSerializer(),
            new FakeUnitOfWork(),
            new InMemoryCatalogAuditLog(),
            bus,
            new FakeCorrelationContext(),
            CancellationToken.None
        );

        Assert.True(result.IsSuccess, result.IsFailure ? result.Error.Code : null);
        OperatorStamps.NoAudit(bus.Published);
    }

    [Fact]
    public async Task UpdateModuleHandler_records_operator_audit()
    {
        var module = Module.Create("wallet", "Wallet", "Wallet module").Value;
        var bus = new CapturingMessageBus();

        var result = await UpdateModuleHandler.Handle(
            new UpdateModuleCommand(
                "wallet",
                "Commercial",
                15m,
                150m,
                OperatorStamps.OperatorId,
                Reason,
                OperatorStamps.Operator
            ),
            new FakeModuleRepo(module),
            new NoOpModuleEditSerializer(),
            new FakeUnitOfWork(),
            new InMemoryCatalogAuditLog(),
            bus,
            new FakeCorrelationContext(),
            CancellationToken.None
        );

        Assert.True(result.IsSuccess, result.IsFailure ? result.Error.Code : null);
        var audit = OperatorStamps.SingleAudit(bus.Published);
        Assert.Equal(SubscriptionOperatorAudit.CatalogAction("module.updated"), audit.Action);
        Assert.Equal(module.Id.ToString(), audit.ResourceId);
        Assert.Equal(Reason, audit.Reason);
    }

    [Fact]
    public async Task RenewSeatHandler_records_operator_audit()
    {
        var tenantId = Guid.NewGuid();
        var nowUtc = DateTime.UtcNow;
        var seat = SubscriptionSeat
            .Purchase(
                tenantId,
                SeatType.Standard,
                SeatSourceType.Manual,
                null,
                Money.Create(15m, "USD").Value,
                BillingCycle.Monthly,
                autoRenew: true,
                Guid.Empty,
                nowUtc
            )
            .Value;
        seat.Activate(nowUtc.AddDays(-25), nowUtc.AddDays(5), Guid.Empty, nowUtc);
        var seats = new CapturingSeatRepo();
        seats.Added.Add(seat);
        var bus = new CapturingMessageBus();

        var result = await RenewSeatHandler.Handle(
            new RenewSeatCommand(tenantId, seat.Id, OperatorStamps.OperatorId, OperatorStamps.Operator),
            seats,
            new FakeSubscriptionRepo(TestSubscriptions.Active(tenantId, nowUtc.AddDays(-15), nowUtc.AddDays(15))),
            new FakeUnitOfWork(),
            bus,
            NullLogger<SubscriptionSeat>.Instance,
            CancellationToken.None
        );

        Assert.True(result.IsSuccess, result.IsFailure ? result.Error.Code : null);
        var audit = OperatorStamps.SingleAudit(bus.Published);
        Assert.Equal(SubscriptionOperatorAudit.SeatRenewed, audit.Action);
        Assert.Equal(seat.Id.ToString(), audit.ResourceId);
        Assert.Equal(tenantId, audit.TargetTenantId);
    }

    private static CreateQuotaAddOnCommand QuotaCommand() =>
        new(
            "addon.calls.minutes_300",
            "Pack",
            "A pack.",
            "communication.max_monthly_minutes",
            null,
            "300",
            null,
            null,
            12m,
            120m,
            OperatorStamps.OperatorId,
            AllowMultipleInstances: true,
            MaxQuantityPerPurchase: 10,
            DisplayCategory: "communication",
            SortOrder: 3,
            EsName: "Paquete",
            EsDescription: "Un paquete."
        );

    private static CreateModuleCommand ModuleCommand() =>
        new("wallet", "Wallet", "Wallet module", "Core", null, null, OperatorStamps.OperatorId);
}
