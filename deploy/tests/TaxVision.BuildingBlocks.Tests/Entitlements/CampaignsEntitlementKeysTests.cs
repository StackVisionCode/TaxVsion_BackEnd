using BuildingBlocks.Entitlements;
using Xunit;

namespace TaxVision.BuildingBlocks.Tests.Entitlements;

/// <summary>CMP-013/018: cuotas gratuitas de Push e In-App y campañas simultáneas, sin ilimitado ni compra.</summary>
public sealed class CampaignsEntitlementKeysTests
{
    [Theory]
    [InlineData("campaigns.push_recipients_per_period")]
    [InlineData("campaigns.inapp_recipients_per_period")]
    public void Recipient_quotas_are_monthly_not_billable_and_capped_at_500000(string key)
    {
        var descriptor = EntitlementKeyRegistry.Find(key)!;

        Assert.Equal(EntitlementKind.Quota, descriptor.Kind);
        Assert.Equal(EntitlementPeriod.SubscriptionMonth, descriptor.Period);
        Assert.Equal(EntitlementAddOnRule.NotSold, descriptor.AddOnRule);
        Assert.Equal(500_000L, descriptor.TechnicalMax);
        Assert.Equal("recipient", descriptor.Unit);
        Assert.Equal("Campaigns", descriptor.OwnerContext);
        Assert.Equal(EntitlementFailureMode.Closed, descriptor.FailureMode);
        Assert.False(descriptor.AllowsUnlimited);
        Assert.False(descriptor.Billable);
    }

    [Fact]
    public void Concurrent_free_runs_are_a_concurrency_key_capped_at_5()
    {
        var descriptor = EntitlementKeyRegistry.Find("campaigns.max_concurrent_free_runs")!;

        Assert.Equal(EntitlementKind.Concurrency, descriptor.Kind);
        Assert.Equal(EntitlementPeriod.Instant, descriptor.Period);
        Assert.Equal(5L, descriptor.TechnicalMax);
        Assert.False(descriptor.AllowsUnlimited);
        Assert.False(descriptor.Billable);
        Assert.Equal(EntitlementRangeVerdict.Within, descriptor.CheckRange(EntitlementValue.Limited(5).Value));
        Assert.Equal(
            EntitlementRangeVerdict.ExceedsTechnicalMaximum,
            descriptor.CheckRange(EntitlementValue.Limited(6).Value)
        );
    }

    [Fact]
    public void An_exception_of_800000_or_unlimited_is_out_of_range()
    {
        var push = EntitlementKeyRegistry.Find("campaigns.push_recipients_per_period")!;

        Assert.Equal(EntitlementRangeVerdict.Within, push.CheckRange(EntitlementValue.Limited(500_000).Value));
        Assert.Equal(
            EntitlementRangeVerdict.ExceedsTechnicalMaximum,
            push.CheckRange(EntitlementValue.Limited(800_000).Value)
        );
        Assert.Equal(EntitlementRangeVerdict.UnlimitedNotAllowed, push.CheckRange(EntitlementValue.Unlimited));
    }
}
