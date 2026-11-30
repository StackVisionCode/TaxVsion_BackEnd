using TaxVision.Campaigns.Domain.Campaigns;
using TaxVision.Campaigns.Domain.ChannelControl;

namespace TaxVision.Campaigns.Tests.Domain;

/// <summary>CMP-019: señal automática de tokens inválidos (más del 20 % en un run de 200 o más).</summary>
public sealed class ChannelSignalTests
{
    private static readonly Guid Tenant = Guid.NewGuid();
    private static readonly DateTime Now = new(2026, 11, 29, 12, 0, 0, DateTimeKind.Utc);

    [Fact]
    public void Thirty_percent_invalid_tokens_in_four_hundred_throttles_the_channel_for_a_day()
    {
        var control = CampaignChannelControl.Open(Tenant, CampaignChannel.Push, Now).Value;

        Assert.True(ChannelSignal.InvalidTokens.IsTrippedBy(attempted: 400, invalid: 120));
        control.ApplyInvalidTokenSignal(Guid.NewGuid(), Now);

        Assert.Equal(CampaignChannelState.TemporarilyThrottled, control.EffectiveState(Now));
        Assert.Equal(Now.AddHours(24), control.BlockedUntilUtc);
        Assert.Equal(ChannelControlReason.InvalidTokens.Code, control.ReasonCode);
        Assert.Equal("System", control.SetBy);
    }

    [Theory]
    [InlineData(199, 100)] // run pequeño: no cuenta
    [InlineData(400, 80)] // 20 % exacto: no supera el umbral
    [InlineData(0, 0)]
    public void Small_runs_or_rates_at_the_threshold_do_not_trip(int attempted, int invalid)
    {
        Assert.False(ChannelSignal.InvalidTokens.IsTrippedBy(attempted, invalid));
    }

    [Fact]
    public void A_second_signal_within_seven_days_suspends_the_channel()
    {
        var control = CampaignChannelControl.Open(Tenant, CampaignChannel.Push, Now).Value;

        control.ApplyInvalidTokenSignal(Guid.NewGuid(), Now);
        control.ApplyInvalidTokenSignal(Guid.NewGuid(), Now.AddDays(3));

        Assert.Equal(CampaignChannelState.SuspendedForAbuse, control.State);
        Assert.Equal(ChannelControlReason.InvalidTokensRepeated.Code, control.ReasonCode);
    }

    [Fact]
    public void A_signal_after_seven_days_throttles_again_instead_of_suspending()
    {
        var control = CampaignChannelControl.Open(Tenant, CampaignChannel.Push, Now).Value;

        control.ApplyInvalidTokenSignal(Guid.NewGuid(), Now);
        control.ApplyInvalidTokenSignal(Guid.NewGuid(), Now.AddDays(8));

        Assert.Equal(CampaignChannelState.TemporarilyThrottled, control.State);
        Assert.Equal(Now.AddDays(9), control.BlockedUntilUtc);
    }

    [Fact]
    public void The_same_run_delivered_twice_counts_once()
    {
        var control = CampaignChannelControl.Open(Tenant, CampaignChannel.Push, Now).Value;
        var runId = Guid.NewGuid();

        control.ApplyInvalidTokenSignal(runId, Now);
        control.ApplyInvalidTokenSignal(runId, Now.AddMinutes(1));

        Assert.Equal(CampaignChannelState.TemporarilyThrottled, control.State);
        Assert.Single(control.History);
    }
}
