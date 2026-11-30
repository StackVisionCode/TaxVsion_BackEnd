using BuildingBlocks.Entitlements;
using Xunit;

namespace TaxVision.BuildingBlocks.Tests.Entitlements;

/// <summary>COM-007: solicitudes de firma enviadas por mes de la suscripción; admite ilimitado y paquetes por cantidad.</summary>
public sealed class SignatureRequestsQuotaKeyTests
{
    [Fact]
    public void Requests_per_period_is_a_monthly_quota_that_allows_unlimited()
    {
        var descriptor = EntitlementKeyRegistry.Find("signature.requests_per_period")!;

        Assert.Equal(EntitlementKind.Quota, descriptor.Kind);
        Assert.Equal(EntitlementDataType.Int, descriptor.ValueType);
        Assert.Equal("request", descriptor.Unit);
        Assert.Equal(EntitlementPeriod.SubscriptionMonth, descriptor.Period);
        Assert.Equal(EntitlementAddOnRule.Sum, descriptor.AddOnRule);
        Assert.True(descriptor.AllowsUnlimited);
        Assert.Equal("Signature", descriptor.OwnerContext);
        Assert.Equal(EntitlementFailureMode.Closed, descriptor.FailureMode);
        Assert.True(descriptor.Billable);
    }

    [Fact]
    public void Unlimited_and_any_count_are_within_range()
    {
        var descriptor = EntitlementKeyRegistry.Find("signature.requests_per_period")!;

        Assert.Equal(EntitlementRangeVerdict.Within, descriptor.CheckRange(EntitlementValue.Unlimited));
        Assert.Equal(EntitlementRangeVerdict.Within, descriptor.CheckRange(EntitlementValue.Limited(0).Value));
        Assert.Equal(EntitlementRangeVerdict.Within, descriptor.CheckRange(EntitlementValue.Limited(250).Value));
    }
}
