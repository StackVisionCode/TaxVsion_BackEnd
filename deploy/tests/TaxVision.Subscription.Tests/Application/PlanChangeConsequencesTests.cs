using Microsoft.Extensions.Logging.Abstractions;
using TaxVision.Subscription.Application.Subscriptions;
using TaxVision.Subscription.Application.Subscriptions.Commands.ChangePlan;
using TaxVision.Subscription.Application.Subscriptions.Queries;
using TaxVision.Subscription.Domain.Plans;
using TaxVision.Subscription.Domain.Subscriptions;
using TaxVision.Subscription.Domain.Usage;
using TaxVision.Subscription.Tests.TestDoubles;
using static TaxVision.Subscription.Tests.TestDoubles.CommercialCatalogFixture;

namespace TaxVision.Subscription.Tests.Application;

/// <summary>
/// F8: la vista previa de un cambio de plan dice qué se pierde o baja (módulos, features, límites) y bloquea un
/// downgrade cuando lo que la oficina ya usa no cabe en el plan destino (p. ej. buzones conectados).
/// </summary>
public sealed class PlanChangeConsequencesTests
{
    [Fact]
    public void Lists_lost_modules_features_and_lower_limits()
    {
        var current = new Dictionary<string, string>
        {
            ["module.meetings"] = "True",
            ["feature.external_drive"] = "True",
            ["signature.requests_per_period"] = "unlimited",
            ["communication.max_participants_per_meeting"] = "10",
            ["seats.max"] = "3",
        };
        var target = new Dictionary<string, string>
        {
            ["module.meetings"] = "False",
            ["feature.external_drive"] = "False",
            ["signature.requests_per_period"] = "250",
            ["communication.max_participants_per_meeting"] = "10",
            ["seats.max"] = "5",
        };

        var consequences = PlanChangeConsequences.Compute(current, target, []);

        Assert.Equal(
            ["feature.external_drive", "module.meetings", "signature.requests_per_period"],
            consequences.Select(c => c.Key).Order()
        );
        Assert.Equal("module_removed", consequences.Single(c => c.Key == "module.meetings").Type);
        Assert.Equal("feature_removed", consequences.Single(c => c.Key == "feature.external_drive").Type);
        var quota = consequences.Single(c => c.Key == "signature.requests_per_period");
        Assert.Equal(("limit_reduced", "unlimited", "250", false), (quota.Type, quota.From, quota.To, quota.Blocking));
    }

    [Fact]
    public void A_capacity_already_used_above_the_target_blocks()
    {
        var current = new Dictionary<string, string> { ["email.max_connected_mailboxes"] = "unlimited" };
        var target = new Dictionary<string, string> { ["email.max_connected_mailboxes"] = "2" };

        var consequences = PlanChangeConsequences.Compute(current, target, [Usage("email.max_connected_mailboxes", 3)]);

        var mailboxes = Assert.Single(consequences);
        Assert.Equal(("over_capacity", 3L, true), (mailboxes.Type, mailboxes.Used, mailboxes.Blocking));
    }

    [Fact]
    public void A_quota_used_this_month_never_blocks()
    {
        var current = new Dictionary<string, string> { ["signature.requests_per_period"] = "unlimited" };
        var target = new Dictionary<string, string> { ["signature.requests_per_period"] = "50" };

        var consequences = PlanChangeConsequences.Compute(
            current,
            target,
            [Usage("signature.requests_per_period", 80)]
        );

        Assert.False(Assert.Single(consequences).Blocking);
    }

    [Fact]
    public async Task The_preview_of_a_downgrade_carries_the_consequences_and_blocks_what_does_not_fit()
    {
        var enterprise = Plan("enterprise", monthly: 99m, yearly: 999m, onSale: true, modules: CommercialModules);
        enterprise.RevisePlatformEntitlements(CommercialEditionMatrix.Enterprise, Guid.Empty, DateTime.UtcNow);
        var pro = Plan("pro", monthly: 69m, yearly: 699m, onSale: true, modules: CommercialModules);
        pro.RevisePlatformEntitlements(CommercialEditionMatrix.Pro, Guid.Empty, DateTime.UtcNow);
        var office = ActiveOn(enterprise);

        var preview = await GetPlanChangePreviewHandler.Handle(
            new GetPlanChangePreviewQuery(office.TenantId, "pro", null),
            new FakeSubscriptionRepo(office),
            new InMemoryPlanRepo(enterprise, pro),
            new FakeSeatRepo(),
            new FakeTenantAddOnRepo(),
            new FakeAddOnDefinitionRepository(),
            new FakeSeatPricingRepository(null),
            FitCheck(enterprise, pro, office, mailboxesInUse: 6),
            CancellationToken.None
        );

        Assert.True(preview.IsSuccess, preview.IsFailure ? preview.Error.Code : null);
        Assert.Equal("Downgrade", preview.Value.Direction);
        Assert.True(preview.Value.Blocked);
        Assert.Equal(PlanChangeConsequences.ExceedsCapacityCode, preview.Value.BlockedReason);
        Assert.Contains(
            preview.Value.Consequences!,
            c => c.Key == "access.client_mobile" && c.Type == "feature_removed"
        );
        Assert.Contains(preview.Value.Consequences!, c => c.Key == "email.max_connected_mailboxes" && c.Blocking);
    }

    // Aprobado 2026-11-30: ejecutar el downgrade bloquea igual que la vista previa (una sola fuente).
    [Theory]
    [InlineData(6, false)]
    [InlineData(5, true)]
    public async Task Executing_a_downgrade_that_does_not_fit_is_rejected(int mailboxesInUse, bool accepted)
    {
        var (enterprise, pro, office) = Scenario();

        var result = await RequestPlanChangeHandler.Handle(
            new RequestPlanChangeCommand(new ChangePlanCommand(office.TenantId, "pro", null, Guid.NewGuid())),
            new FakeSubscriptionRepo(office),
            new InMemoryPlanRepo(enterprise, pro),
            new FakeSeatRepo(),
            FitCheck(enterprise, pro, office, mailboxesInUse),
            new FakeUnitOfWork(),
            new CapturingMessageBus(),
            new FakeCorrelationContext(),
            new FakeSubscriptionAuditLogWriter(),
            NullLogger<TenantSubscription>.Instance,
            new FakeTenantAddOnRepo(),
            new FakeAddOnDefinitionRepository(),
            new FakeSeatPricingRepository(null),
            CancellationToken.None
        );

        Assert.Equal(accepted, result.IsSuccess);
        if (!accepted)
        {
            Assert.Equal(PlanChangeConsequences.ExceedsCapacityCode, result.Error.Code);
            Assert.Empty(office.PendingDowngrades);
        }
    }

    private static (SubscriptionPlan Enterprise, SubscriptionPlan Pro, TenantSubscription Office) Scenario()
    {
        var enterprise = Plan("enterprise", monthly: 99m, yearly: 999m, onSale: true, modules: CommercialModules);
        enterprise.RevisePlatformEntitlements(CommercialEditionMatrix.Enterprise, Guid.Empty, DateTime.UtcNow);
        var pro = Plan("pro", monthly: 69m, yearly: 699m, onSale: true, modules: CommercialModules);
        pro.RevisePlatformEntitlements(CommercialEditionMatrix.Pro, Guid.Empty, DateTime.UtcNow);
        return (enterprise, pro, ActiveOn(enterprise));
    }

    private static PlanChangeFitCheck FitCheck(
        SubscriptionPlan enterprise,
        SubscriptionPlan pro,
        TenantSubscription office,
        int mailboxesInUse
    ) =>
        new(
            new InMemoryPlanRepo(enterprise, pro),
            new FakeModuleRepo(Modules()),
            new FakeTenantUsageSummaryRepository(
                Usage("email.max_connected_mailboxes", mailboxesInUse, office.TenantId)
            ),
            FakeTenantUserCountClient.WithActive(1)
        );

    private static TenantUsageSummary Usage(string key, long used, Guid? tenantId = null)
    {
        var start = DateTime.UtcNow.AddDays(-3);
        return TenantUsageSummary
            .Create(
                tenantId ?? Guid.NewGuid(),
                TenantUsageReading
                    .Create(key, start.ToString("yyyy-MM-dd"), start, start.AddMonths(1), used, 0, 1, DateTime.UtcNow)
                    .Value
            )
            .Value;
    }
}
