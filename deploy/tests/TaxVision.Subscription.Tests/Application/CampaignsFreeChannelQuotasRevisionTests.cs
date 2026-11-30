using TaxVision.Subscription.Application.Catalog.Revisions;
using TaxVision.Subscription.Application.Subscriptions.IntegrationEvents;
using TaxVision.Subscription.Application.Usage.Queries;
using TaxVision.Subscription.Domain.Catalog;
using TaxVision.Subscription.Domain.Entitlements;
using TaxVision.Subscription.Domain.Plans;
using TaxVision.Subscription.Domain.Usage;
using TaxVision.Subscription.Domain.ValueObjects;
using TaxVision.Subscription.Tests.TestDoubles;

namespace TaxVision.Subscription.Tests.Application;

/// <summary>
/// CMP-013: Push e In-App por plan (Enterprise 100 000, Pro 25 000, Starter 5 000; dos campañas a la vez). Las
/// ediciones publicadas las reciben con una revisión del catálogo; quien sigue en una edición vieja usa el valor de
/// plataforma.
/// </summary>
public sealed class CampaignsFreeChannelQuotasRevisionTests
{
    private const string Push = CampaignsEntitlementCatalog.PushRecipientsPerPeriod;
    private const string InApp = CampaignsEntitlementCatalog.InAppRecipientsPerPeriod;
    private const string Concurrent = CampaignsEntitlementCatalog.MaxConcurrentFreeRuns;

    [Fact]
    public void Platform_values_are_100000_per_channel_and_two_runs()
    {
        var defaults = EntitlementKeyCatalog.PlatformDefaults.ToDictionary(seed => seed.Key, seed => seed.DefaultValue);

        Assert.Equal("100000", defaults[Push]);
        Assert.Equal("100000", defaults[InApp]);
        Assert.Equal("2", defaults[Concurrent]);
    }

    [Fact]
    public async Task Each_published_edition_gets_its_plan_values_and_keeps_the_rest()
    {
        var (starter, pro, enterprise) = (Plan("starter"), Plan("pro"), Plan("enterprise"));
        var oldPro = pro.GetPublishedVersion()!;

        var result = await ApplyAsync(starter, pro, enterprise);

        Assert.True(result.IsSuccess, result.IsFailure ? result.Error.Message : null);
        AssertValues(enterprise, "100000", "100000", "2");
        AssertValues(pro, "25000", "25000", "2");
        AssertValues(starter, "5000", "5000", "2");
        Assert.Equal("25", Value(enterprise.GetPublishedVersion()!, "seats.max"));
        // La edición vieja no cambia: quien la tiene sigue con el valor de plataforma.
        Assert.NotEqual(oldPro.Id, pro.GetPublishedVersion()!.Id);
        Assert.Equal("100000", Value(oldPro, Push));
    }

    [Fact]
    public async Task Running_it_twice_creates_no_extra_editions()
    {
        SubscriptionPlan[] plans = [Plan("starter"), Plan("pro"), Plan("enterprise")];
        await ApplyAsync(plans);
        var versions = plans.Sum(plan => plan.Versions.Count);

        var again = await ApplyAsync(plans);

        Assert.True(again.IsSuccess);
        Assert.Equal(versions, plans.Sum(plan => plan.Versions.Count));
    }

    [Fact]
    public async Task A_plan_the_catalog_does_not_have_is_skipped()
    {
        var enterprise = Plan("enterprise");

        var result = await ApplyAsync(enterprise);

        Assert.True(result.IsSuccess);
        AssertValues(enterprise, "100000", "100000", "2");
    }

    [Fact]
    public void An_office_on_an_old_edition_gets_the_platform_values_and_sees_them_in_its_usage()
    {
        var oldEdition = Plan("pro").GetPublishedVersion()!;

        var entries = ContractedEntitlementPolicy.BaseEntries(oldEdition, [Customers()], grantsAccess: true).Value;
        var start = DateTime.UtcNow.AddDays(-2);
        var items = MyUsageItemMapper.Map(
            Snapshot(entries.Values),
            [Summary(Push, start, 1_200, 300)],
            commercial: null,
            DateTime.UtcNow
        );

        var push = items.Single(item => item.Key == Push);
        Assert.Equal(100_000, push.Value.Limit);
        Assert.Equal(1_200, push.Used);
        Assert.Equal(300, push.Reserved);
        Assert.Equal(98_500, push.Remaining);
        Assert.Equal("Quota", push.Kind);
        var inApp = items.Single(item => item.Key == InApp);
        Assert.Equal(100_000, inApp.Value.Limit);
        Assert.Null(inApp.Used);
    }

    [Theory]
    [InlineData(Push, "800000", false)]
    [InlineData(InApp, "500000", true)]
    [InlineData(Concurrent, "6", false)]
    [InlineData(Concurrent, "5", true)]
    public void An_office_exception_is_checked_against_the_technical_maximum(string key, string value, bool accepted)
    {
        var granted = TenantEntitlementOverride.Grant(
            Guid.NewGuid(),
            EntitlementKey.Create(key).Value,
            EntitlementValueType.Int,
            value,
            "Growing office",
            null,
            Guid.NewGuid(),
            DateTime.UtcNow
        );

        Assert.Equal(accepted, granted.IsSuccess);
        if (!accepted)
            Assert.Equal("EntitlementOverride.ExceedsTechnicalMaximum", granted.Error.Code);
    }

    [Fact]
    public void An_unlimited_exception_is_rejected()
    {
        var granted = TenantEntitlementOverride.Grant(
            Guid.NewGuid(),
            EntitlementKey.Create(Push).Value,
            EntitlementValueType.Int,
            "unlimited",
            "r",
            null,
            Guid.NewGuid(),
            DateTime.UtcNow
        );

        Assert.Equal("EntitlementOverride.UnlimitedNotAllowed", granted.Error.Code);
    }

    private static Task<BuildingBlocks.Results.Result<string>> ApplyAsync(params SubscriptionPlan[] plans)
    {
        var revision = new CampaignsFreeChannelQuotasRevision();
        return revision.ApplyAsync(
            new CatalogRevisionContext(
                new InMemoryPlanRepo(plans),
                new InMemoryPlanSubscriptions([]),
                new SubscriptionOptions { DefaultPlanCode = "enterprise" },
                new InMemoryCatalogAuditLog(),
                new FakeSubscriptionAuditLogWriter(),
                CatalogAuditActor.Deploy(revision.Id),
                DateTime.UtcNow
            ),
            CancellationToken.None
        );
    }

    private static void AssertValues(SubscriptionPlan plan, string push, string inApp, string concurrent)
    {
        var published = plan.GetPublishedVersion()!;
        Assert.Equal(push, Value(published, Push));
        Assert.Equal(inApp, Value(published, InApp));
        Assert.Equal(concurrent, Value(published, Concurrent));
    }

    private static string? Value(SubscriptionPlanVersion version, string key) =>
        version.Entitlements.FirstOrDefault(entitlement => entitlement.Key.Value == key)?.DefaultValue;

    private static SubscriptionPlan Plan(string code)
    {
        var nowUtc = DateTime.UtcNow;
        var plan = SubscriptionPlan
            .Create(PlanCode.Create(code).Value, code, $"{code} plan", PlanTier.Pro, Guid.Empty, nowUtc)
            .Value;
        var version = SubscriptionPlanVersion.Create(plan.Id, 1, 14, [BillingCycle.Monthly, BillingCycle.Yearly]).Value;
        version.AddEntitlementDefinition(
            PlanEntitlementDefinition
                .Create(version.Id, EntitlementKey.Create("seats.max").Value, EntitlementValueType.Int, "25", "seats")
                .Value
        );
        version.AddFeature(
            PlanFeature.Create(version.Id, EntitlementKey.Create("module.customers").Value, true, "customers").Value
        );
        version.AddPriceTier(
            PlanPriceTier.Create(version.Id, BillingCycle.Monthly, 1, null, Money.Create(99m, "USD").Value).Value
        );
        plan.AddVersion(version, Guid.Empty, nowUtc);
        plan.PublishVersion(version.Id, nowUtc, Guid.Empty, nowUtc);
        plan.ClearDomainEvents();
        return plan;
    }

    private static Module Customers() => Module.Create("customers", "customers", "customers").Value;

    private static TenantEntitlementSnapshot Snapshot(IEnumerable<EntitlementEntry> entries) =>
        TenantEntitlementSnapshot
            .Rebuild(Guid.NewGuid(), 0, "pro", Guid.NewGuid(), "Active", 1, 0, entries.ToList(), DateTime.UtcNow)
            .Value;

    private static TenantUsageSummary Summary(string key, DateTime start, long used, long reserved) =>
        TenantUsageSummary
            .Create(
                Guid.NewGuid(),
                TenantUsageReading
                    .Create(
                        key,
                        start.ToString("yyyy-MM-dd"),
                        start,
                        start.AddMonths(1),
                        used,
                        reserved,
                        1,
                        DateTime.UtcNow
                    )
                    .Value
            )
            .Value;
}
