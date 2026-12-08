using TaxVision.Subscription.Application.Subscriptions;
using TaxVision.Subscription.Application.Subscriptions.Operator;
using TaxVision.Subscription.Domain.Plans;
using TaxVision.Subscription.Domain.Quotas;
using TaxVision.Subscription.Domain.Subscriptions;
using TaxVision.Subscription.Domain.Usage;
using TaxVision.Subscription.Tests.TestDoubles;
using static TaxVision.Subscription.Tests.TestDoubles.CommercialCatalogFixture;

namespace TaxVision.Subscription.Tests.Application;

/// <summary>
/// V2-F6-L04: la simulación de un cambio de plan por el operador dice qué claves cambian, cuáles quedarían por debajo
/// del consumo, cuáles bloquearían por estar en Enforce y cuánto se cobra, con un token que caduca. No cambia nada.
/// </summary>
public sealed class PlanChangePreviewTests
{
    private static readonly DateTime Now = DateTime.UtcNow;

    [Fact]
    public async Task Flags_keys_below_current_usage()
    {
        var world = Scenario();

        var preview = (await PreviewAsync(world)).Value;

        Assert.Equal("Downgrade", preview.Change.Direction);
        Assert.Contains(preview.EntitlementDelta, d => d.Key == "email.max_connected_mailboxes" && d.Used == 6);
        Assert.Contains("email.max_connected_mailboxes", preview.KeysBelowUsage);
        Assert.Contains("signature.requests_per_period", preview.KeysBelowUsage);
        Assert.Equal(["signature.requests_per_period"], preview.EnforcedQuotaBlocks);
        Assert.Equal(Now + PlanChangePreviewToken.Lifetime, preview.PreviewExpiresAtUtc);
        Assert.False(string.IsNullOrWhiteSpace(preview.PreviewToken));
    }

    [Fact]
    public async Task Changes_nothing()
    {
        var world = Scenario();

        await PreviewAsync(world);

        Assert.Empty(world.Office.PendingDowngrades);
        Assert.Empty(world.Office.PlanChangeRequests);
        Assert.Equal("enterprise", world.Office.PlanCode);
    }

    [Fact]
    public async Task The_token_expires()
    {
        var world = Scenario();
        var preview = (await PreviewAsync(world)).Value;

        Assert.True(PlanChangePreviewToken.TryReadExpiry(preview.PreviewToken, out var expiresAtUtc));
        Assert.True(
            PlanChangePreviewToken.IsExpired(
                expiresAtUtc,
                Now + PlanChangePreviewToken.Lifetime.Add(TimeSpan.FromSeconds(1))
            )
        );
        Assert.False(PlanChangePreviewToken.IsExpired(expiresAtUtc, Now));
    }

    internal sealed record World(
        SubscriptionPlan Enterprise,
        SubscriptionPlan Pro,
        TenantSubscription Office,
        OperatorPlanChangePreviewer Previewer
    );

    internal static World Scenario(int mailboxesInUse = 6)
    {
        var enterprise = Plan("enterprise", monthly: 99m, yearly: 999m, onSale: true, modules: CommercialModules);
        enterprise.RevisePlatformEntitlements(CommercialEditionMatrix.Enterprise, Guid.Empty, DateTime.UtcNow);
        var pro = Plan("pro", monthly: 69m, yearly: 699m, onSale: true, modules: CommercialModules);
        pro.RevisePlatformEntitlements(CommercialEditionMatrix.Pro, Guid.Empty, DateTime.UtcNow);
        var office = ActiveOn(enterprise);
        var usage = new FakeTenantUsageSummaryRepository(
            Usage("email.max_connected_mailboxes", mailboxesInUse, office.TenantId),
            Usage("signature.requests_per_period", 300, office.TenantId)
        );
        var plans = new InMemoryPlanRepo(enterprise, pro);
        var modules = new FakeModuleRepo(Modules());
        var previewer = new OperatorPlanChangePreviewer(
            new FakeSubscriptionRepo(office),
            plans,
            modules,
            new FakeSeatRepo(),
            new FakeTenantAddOnRepo(),
            new FakeAddOnDefinitionRepository(),
            new FakeSeatPricingRepository(null),
            new PlanChangeFitCheck(
                plans,
                modules,
                usage,
                FakeTenantUserCountClient.WithActive(1),
                new FakeSubscriberMigrationReads(),
                new FakeStorageUsageClient()
            ),
            usage,
            new InMemoryQuotaModes()
                .With("signature.requests_per_period", QuotaEnforcementState.Enforce)
                .With("email.max_connected_mailboxes", QuotaEnforcementState.Measure)
        );
        return new World(enterprise, pro, office, previewer);
    }

    private static Task<BuildingBlocks.Results.Result<OperatorPlanChangePreviewResponse>> PreviewAsync(World world) =>
        world.Previewer.PreviewAsync(world.Office.TenantId, "pro", null, Now, CancellationToken.None);

    private static TenantUsageSummary Usage(string key, long used, Guid tenantId)
    {
        var start = DateTime.UtcNow.AddDays(-3);
        return TenantUsageSummary
            .Create(
                tenantId,
                TenantUsageReading
                    .Create(key, start.ToString("yyyy-MM-dd"), start, start.AddMonths(1), used, 0, 1, DateTime.UtcNow)
                    .Value
            )
            .Value;
    }
}
