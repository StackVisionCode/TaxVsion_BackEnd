using BuildingBlocks.Entitlements;
using Xunit;

namespace TaxVision.BuildingBlocks.Tests.Entitlements;

/// <summary>COM-011 y COM-014b: tope de buzones conectados y los tres derechos de acceso por aplicación.</summary>
public sealed class MailboxAndAccessEntitlementKeysTests
{
    [Fact]
    public void Connected_mailboxes_is_a_capacity_owned_by_connectors_that_allows_unlimited()
    {
        var descriptor = EntitlementKeyRegistry.Find("email.max_connected_mailboxes")!;

        Assert.Equal(EntitlementKind.Capacity, descriptor.Kind);
        Assert.Equal(EntitlementDataType.Int, descriptor.ValueType);
        Assert.Equal("mailbox", descriptor.Unit);
        Assert.Equal(EntitlementPeriod.None, descriptor.Period);
        Assert.Equal(EntitlementAddOnRule.Sum, descriptor.AddOnRule);
        Assert.Equal("Connectors", descriptor.OwnerContext);
        Assert.True(descriptor.AllowsUnlimited);
        Assert.True(descriptor.Billable);
        Assert.Equal(EntitlementRangeVerdict.Within, descriptor.CheckRange(EntitlementValue.Unlimited));
        Assert.Equal(EntitlementRangeVerdict.Within, descriptor.CheckRange(EntitlementValue.Limited(5).Value));
    }

    [Theory]
    [InlineData("access.client_portal", "Auth")]
    [InlineData("access.client_mobile", "Mobile")]
    [InlineData("access.crm_mobile", "Mobile")]
    public void Access_keys_are_features_sold_with_or_and_fail_open(string key, string owner)
    {
        var descriptor = EntitlementKeyRegistry.Find(key)!;

        Assert.Equal(EntitlementKind.Feature, descriptor.Kind);
        Assert.Equal(EntitlementDataType.Bool, descriptor.ValueType);
        Assert.Equal(EntitlementAddOnRule.Or, descriptor.AddOnRule);
        Assert.Equal(owner, descriptor.OwnerContext);
        Assert.Equal(EntitlementFailureMode.Open, descriptor.FailureMode);
        Assert.False(descriptor.AllowsUnlimited);
        Assert.True(EntitlementKeyRegistry.RequiresFeatureGrant(key));
    }
}
