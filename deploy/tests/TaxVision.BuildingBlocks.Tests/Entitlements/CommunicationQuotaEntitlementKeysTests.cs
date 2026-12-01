using BuildingBlocks.Entitlements;
using Xunit;

namespace TaxVision.BuildingBlocks.Tests.Entitlements;

/// <summary>COM-009: minutos de grabación y de transcripción al mes y reuniones simultáneas; admiten ilimitado.</summary>
public sealed class CommunicationQuotaEntitlementKeysTests
{
    [Theory]
    [InlineData("communication.recording_minutes_per_period")]
    [InlineData("communication.transcript_minutes_per_period")]
    public void Minute_quotas_are_monthly_billable_and_allow_unlimited(string key)
    {
        var descriptor = EntitlementKeyRegistry.Find(key)!;

        Assert.Equal(EntitlementKind.Quota, descriptor.Kind);
        Assert.Equal(EntitlementPeriod.SubscriptionMonth, descriptor.Period);
        Assert.Equal(EntitlementAddOnRule.Sum, descriptor.AddOnRule);
        Assert.Equal("minute", descriptor.Unit);
        Assert.Equal("Communication", descriptor.OwnerContext);
        Assert.Equal(EntitlementFailureMode.Closed, descriptor.FailureMode);
        Assert.True(descriptor.AllowsUnlimited);
        Assert.True(descriptor.Billable);
        Assert.Equal(EntitlementRangeVerdict.Within, descriptor.CheckRange(EntitlementValue.Unlimited));
    }

    // Decisión del dueño (2026-12-01): el cupo de minutos al mes cuenta solo las videollamadas; la clave no cambia.
    [Fact]
    public void Monthly_minutes_are_named_as_video_call_minutes()
    {
        var labels = EntitlementKeyRegistry.Find("communication.max_monthly_minutes")!.Labels;

        Assert.Equal(
            ("Video call minutes per month", "Minutos de videollamada al mes"),
            (labels.En.Name, labels.Es.Name)
        );
        Assert.Contains("video", labels.En.Description, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("audio", labels.Es.Description, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void Concurrent_meetings_is_a_concurrency_key_that_allows_unlimited()
    {
        var descriptor = EntitlementKeyRegistry.Find("communication.max_concurrent_meetings")!;

        Assert.Equal(EntitlementKind.Concurrency, descriptor.Kind);
        Assert.Equal(EntitlementPeriod.Instant, descriptor.Period);
        Assert.Equal("meeting", descriptor.Unit);
        Assert.True(descriptor.AllowsUnlimited);
        Assert.Equal(EntitlementRangeVerdict.Within, descriptor.CheckRange(EntitlementValue.Unlimited));
        Assert.Equal(
            EntitlementRangeVerdict.ExceedsTechnicalMaximum,
            descriptor.CheckRange(EntitlementValue.Limited(descriptor.TechnicalMax!.Value + 1).Value)
        );
    }
}
