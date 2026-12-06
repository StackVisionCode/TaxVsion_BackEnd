using TaxVision.Subscription.Domain.AddOns;
using TaxVision.Subscription.Domain.Entitlements;
using TaxVision.Subscription.Domain.ValueObjects;

namespace TaxVision.Subscription.Tests.Domain;

public sealed class AddOnCapabilityPauseTests
{
    private static readonly HashSet<string> CrmPaused = new(StringComparer.Ordinal) { "access.crm_mobile" };

    [Fact]
    public void An_add_on_whose_only_capability_is_paused_is_fully_paused()
    {
        var crm = Feature("addon.access.crm_mobile", "access.crm_mobile");

        Assert.True(crm.IsFullyPausedBy(CrmPaused));
        Assert.Equal(["access.crm_mobile"], crm.PausedCapabilities(CrmPaused));
    }

    [Fact]
    public void A_bundle_with_one_paused_part_stays_live_and_names_the_paused_part()
    {
        var bundle = Feature("addon.access.mobile_bundle", "access.client_mobile", "access.crm_mobile");

        Assert.False(bundle.IsFullyPausedBy(CrmPaused));
        Assert.Equal(["access.crm_mobile"], bundle.PausedCapabilities(CrmPaused));
    }

    [Fact]
    public void An_add_on_with_nothing_paused_is_not_affected()
    {
        var client = Feature("addon.access.client_mobile", "access.client_mobile");

        Assert.False(client.IsFullyPausedBy(CrmPaused));
        Assert.Empty(client.PausedCapabilities(CrmPaused));
    }

    [Fact]
    public void A_quota_add_on_is_never_paused_by_a_feature()
    {
        var quota = Definition("addon.signature.requests");
        quota.AddEntitlementDefinition(
            AddOnEntitlementDefinition
                .Create(
                    quota.Id,
                    EntitlementKey.Create("signature.requests_per_period").Value,
                    EntitlementValueType.Int,
                    "50",
                    AddOnMergeStrategy.Sum
                )
                .Value
        );

        Assert.False(quota.IsFullyPausedBy(CrmPaused));
    }

    [Fact]
    public void An_add_on_that_grants_nothing_is_not_paused()
    {
        Assert.False(Definition("addon.empty").IsFullyPausedBy(CrmPaused));
    }

    private static AddOnDefinition Feature(string code, params string[] keys)
    {
        var definition = Definition(code);
        foreach (var key in keys)
            definition.AddFeature(AddOnFeature.Create(definition.Id, EntitlementKey.Create(key).Value, true).Value);
        return definition;
    }

    private static AddOnDefinition Definition(string code) =>
        AddOnDefinition
            .Create(
                AddOnCode.Create(code).Value,
                code,
                "desc",
                "feature",
                allowMultipleInstances: false,
                [BillingCycle.Monthly],
                Guid.Empty,
                DateTime.UtcNow
            )
            .Value;
}
