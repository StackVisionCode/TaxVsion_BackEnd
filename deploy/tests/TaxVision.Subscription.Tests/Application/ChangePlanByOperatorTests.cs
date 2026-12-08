using BuildingBlocks.Messaging.PlatformIntegrationEvents;
using BuildingBlocks.Results;
using Microsoft.Extensions.Logging.Abstractions;
using TaxVision.Subscription.Application.Subscriptions;
using TaxVision.Subscription.Application.Subscriptions.Commands.ChangePlan;
using TaxVision.Subscription.Application.Subscriptions.Operator;
using TaxVision.Subscription.Domain.Subscriptions;
using TaxVision.Subscription.Tests.TestDoubles;
using Wolverine;
using static TaxVision.Subscription.Tests.TestDoubles.CommercialCatalogFixture;

namespace TaxVision.Subscription.Tests.Application;

/// <summary>
/// V2-F6-L05: el operador cambia el plan de una oficina con el token de la vista previa, motivo y el MISMO camino del
/// agregado que el cambio de la oficina: mismo cobro, mismos eventos; además deja su registro de auditoría.
/// </summary>
public sealed class ChangePlanByOperatorTests
{
    private static readonly Guid OperatorId = Guid.NewGuid();
    private const string Reason = "Customer asked by phone, ticket 123";

    [Fact]
    public async Task Requires_valid_preview_token()
    {
        var world = PlanChangePreviewTests.Scenario(mailboxesInUse: 5);
        var preview = (
            await world.Previewer.PreviewAsync(
                world.Office.TenantId,
                "pro",
                null,
                DateTime.UtcNow,
                CancellationToken.None
            )
        ).Value;

        Assert.Equal("Subscription.PlanChangePreviewRequired", (await ChangeAsync(world, null)).Error.Code);
        var forged = PlanChangePreviewToken.Issue(DateTime.UtcNow.AddMinutes(5), "another state");
        Assert.Equal("Subscription.PlanChangePreviewStale", (await ChangeAsync(world, forged)).Error.Code);
        Assert.Equal("Subscription.PlanChangePreviewStale", (await ChangeAsync(world, "garbage")).Error.Code);
        var expired = PlanChangePreviewToken.Issue(DateTime.UtcNow.AddMinutes(-1), "anything");
        Assert.Equal("Subscription.PlanChangePreviewExpired", (await ChangeAsync(world, expired)).Error.Code);
        Assert.Equal(
            "Platform.ReasonInvalid",
            (await ChangeAsync(world, preview.PreviewToken, reason: "short")).Error.Code
        );

        var accepted = await ChangeAsync(world, preview.PreviewToken);

        Assert.Equal("Marker.Reached", accepted.Error.Code);
    }

    [Fact]
    public async Task A_change_after_the_preview_makes_the_token_stale()
    {
        var world = PlanChangePreviewTests.Scenario(mailboxesInUse: 5);
        var preview = (
            await world.Previewer.PreviewAsync(
                world.Office.TenantId,
                "pro",
                null,
                DateTime.UtcNow,
                CancellationToken.None
            )
        ).Value;

        var other = await ChangeAsync(world, preview.PreviewToken, billingCycle: "Yearly");

        Assert.Equal("Subscription.PlanChangePreviewStale", other.Error.Code);
    }

    [Fact]
    public async Task Publishes_the_same_events_as_office_change()
    {
        var byOffice = Upgrade();
        var byOperator = Upgrade();

        var office = await RequestAsync(
            byOffice,
            new ChangePlanCommand(byOffice.Office.TenantId, "enterprise", null, Guid.NewGuid())
        );
        var platform = await RequestAsync(
            byOperator,
            new ChangePlanCommand(
                byOperator.Office.TenantId,
                "enterprise",
                null,
                OperatorId,
                OperatorReason: Reason,
                Operator: new PlatformOperatorStamp(OperatorId, "127.0.0.1", "corr")
            )
        );

        Assert.True(office.IsSuccess && platform.IsSuccess);
        Assert.Equal(EventTypes(byOffice.Bus), EventTypes(byOperator.Bus));
        Assert.Contains(
            byOperator.Bus.Published,
            m => m is BuildingBlocks.Messaging.SubscriptionIntegrationEvents.SubscriptionPlanChangeDueIntegrationEvent
        );
        Assert.Equal(
            byOffice.Office.PlanChangeRequests.Single().ChargeAmountCents,
            byOperator.Office.PlanChangeRequests.Single().ChargeAmountCents
        );
        var audit = Assert.Single(byOperator.Bus.Published.OfType<PlatformOperatorActionRecordedIntegrationEvent>());
        Assert.Equal("subscription.plan_changed_by_operator", audit.Action);
        Assert.Empty(byOffice.Bus.Published.OfType<PlatformOperatorActionRecordedIntegrationEvent>());
    }

    private static string[] EventTypes(CapturingMessageBus bus) =>
        bus
            .Published.Where(m => m is not PlatformOperatorActionRecordedIntegrationEvent)
            .Select(m => m.GetType().Name)
            .Order(StringComparer.Ordinal)
            .ToArray();

    private static async Task<Result<ChangePlanResult>> ChangeAsync(
        PlanChangePreviewTests.World world,
        string? token,
        string reason = Reason,
        string? billingCycle = null
    )
    {
        var bus = new TestMessageContext();
        bus.WhenInvokedMessageOf<ChangePlanCommand>(c =>
                c.RequestedByUserId == OperatorId && c.OperatorReason == reason && c.Operator is not null
            )
            .RespondWith(Result.Failure<ChangePlanResult>(new Error("Marker.Reached", "x")));

        return await ChangePlanByOperatorHandler.Handle(
            new ChangePlanByOperatorCommand(
                world.Office.TenantId,
                "pro",
                billingCycle,
                token,
                reason,
                OperatorId,
                new PlatformOperatorStamp(OperatorId, "127.0.0.1", "corr")
            ),
            world.Previewer,
            bus,
            CancellationToken.None
        );
    }

    private sealed record UpgradeWorld(
        TenantSubscription Office,
        TaxVision.Subscription.Domain.Plans.SubscriptionPlan Pro,
        TaxVision.Subscription.Domain.Plans.SubscriptionPlan Enterprise,
        CapturingMessageBus Bus
    );

    private static UpgradeWorld Upgrade()
    {
        var enterprise = Plan("enterprise", monthly: 99m, yearly: 999m, onSale: true, modules: CommercialModules);
        var pro = Plan("pro", monthly: 69m, yearly: 699m, onSale: true, modules: CommercialModules);
        return new UpgradeWorld(ActiveOn(pro), pro, enterprise, new CapturingMessageBus());
    }

    private static Task<Result<PlanChangeRequested>> RequestAsync(UpgradeWorld world, ChangePlanCommand command)
    {
        var plans = new InMemoryPlanRepo(world.Pro, world.Enterprise);
        return RequestPlanChangeHandler.Handle(
            new RequestPlanChangeCommand(command),
            new FakeSubscriptionRepo(world.Office),
            plans,
            new FakeSeatRepo(),
            new PlanChangeFitCheck(
                plans,
                new FakeModuleRepo(Modules()),
                new FakeTenantUsageSummaryRepository(),
                FakeTenantUserCountClient.WithActive(1),
                new FakeSubscriberMigrationReads(),
                new FakeStorageUsageClient()
            ),
            new FakeUnitOfWork(),
            world.Bus,
            new FakeCorrelationContext(),
            new FakeSubscriptionAuditLogWriter(),
            NullLogger<TenantSubscription>.Instance,
            new FakeTenantAddOnRepo(),
            new FakeAddOnDefinitionRepository(),
            new FakeSeatPricingRepository(null),
            CancellationToken.None
        );
    }
}
