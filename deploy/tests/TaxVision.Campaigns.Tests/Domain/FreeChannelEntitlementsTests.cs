using TaxVision.Campaigns.Domain.Campaigns;
using TaxVision.Campaigns.Domain.FreeChannels;
using TaxVision.Campaigns.Domain.RateLimiting;

namespace TaxVision.Campaigns.Tests.Domain;

/// <summary>
/// CMP-013/018: el valor efectivo sale de la foto de derechos; sin dato, el de plataforma (100 000 por canal, dos
/// campañas a la vez); nunca ilimitado ni por encima del máximo técnico.
/// </summary>
public sealed class FreeChannelEntitlementsTests
{
    [Fact]
    public void Without_the_keys_the_platform_values_apply()
    {
        var resolved = FreeChannelEntitlements.Resolve(null, anchorUtc: null);

        Assert.Equal(100_000, resolved.RecipientsFor(CampaignChannel.Push));
        Assert.Equal(100_000, resolved.RecipientsFor(CampaignChannel.InApp));
        Assert.Equal(2, resolved.MaxConcurrentRuns);
    }

    [Fact]
    public void Plan_values_and_exceptions_come_from_the_snapshot_capped_at_the_technical_maximum()
    {
        var anchor = new DateTime(2026, 10, 15, 0, 0, 0, DateTimeKind.Utc);
        var resolved = FreeChannelEntitlements.Resolve(
            new Dictionary<string, string>
            {
                [FreeChannelEntitlementKeys.PushRecipientsPerPeriod] = "25000",
                [FreeChannelEntitlementKeys.InAppRecipientsPerPeriod] = "900000",
                [FreeChannelEntitlementKeys.MaxConcurrentFreeRuns] = "unlimited",
            },
            anchor
        );

        Assert.Equal(25_000, resolved.RecipientsFor(CampaignChannel.Push));
        Assert.Equal(500_000, resolved.RecipientsFor(CampaignChannel.InApp));
        Assert.Equal(5, resolved.MaxConcurrentRuns);
        Assert.Equal(anchor, resolved.PeriodAnchorUtc);
    }

    [Fact]
    public void An_unreadable_value_falls_back_to_the_platform_value()
    {
        var resolved = FreeChannelEntitlements.Resolve(
            new Dictionary<string, string> { [FreeChannelEntitlementKeys.PushRecipientsPerPeriod] = "lots" },
            null
        );

        Assert.Equal(100_000, resolved.RecipientsFor(CampaignChannel.Push));
    }

    [Theory]
    [InlineData(79_000L, 79_999L, null)]
    [InlineData(79_000L, 80_000L, 80)]
    [InlineData(90_000L, 100_000L, 100)]
    [InlineData(70_000L, 120_000L, 100)]
    [InlineData(100_000L, 100_500L, null)]
    public void Crossing_80_or_100_percent_is_detected_once(long before, long after, int? crossed)
    {
        Assert.Equal(crossed, FreeChannelQuotaThreshold.Crossed(before, after, limit: 100_000));
    }

    [Fact]
    public void The_projection_keeps_only_the_campaigns_keys_and_the_period_anchor()
    {
        var projection = TenantPlanCodeProjection.Create(Guid.NewGuid(), "pro", 3);
        var anchor = new DateTime(2026, 11, 3, 5, 0, 0, DateTimeKind.Utc);

        projection.ApplyEntitlementValues(
            3,
            new Dictionary<string, string>
            {
                [FreeChannelEntitlementKeys.PushRecipientsPerPeriod] = "25000",
                ["seats.max"] = "10",
            },
            anchor
        );
        projection.ApplyEntitlementValues(2, new Dictionary<string, string>(), null);

        Assert.Equal(
            new Dictionary<string, string> { [FreeChannelEntitlementKeys.PushRecipientsPerPeriod] = "25000" },
            projection.EntitlementValues
        );
        Assert.Equal(anchor, projection.CurrentPeriodStartUtc);
    }
}
