using TaxVision.Campaigns.Domain.Campaigns;
using TaxVision.Campaigns.Domain.ChannelControl;

namespace TaxVision.Campaigns.Tests.Domain;

/// <summary>CMP-019: estado del canal Push o In-App de una oficina, con historial y recuperación con motivo.</summary>
public sealed class CampaignChannelControlTests
{
    private static readonly Guid Tenant = Guid.NewGuid();
    private static readonly Guid Admin = Guid.NewGuid();
    private static readonly DateTime Now = new(2026, 11, 29, 12, 0, 0, DateTimeKind.Utc);

    private static ChannelControlReason Reason(string code = "complaint", string? note = "Reviewed by support") =>
        ChannelControlReason.Create(code, note).Value;

    private static CampaignChannelControl NewPush() =>
        CampaignChannelControl.Open(Tenant, CampaignChannel.Push, Now).Value;

    [Fact]
    public void A_new_control_is_available_and_lets_new_runs_through()
    {
        var control = NewPush();

        Assert.Equal(CampaignChannelState.Available, control.EffectiveState(Now));
        Assert.False(control.BlocksNewRuns(Now));
        Assert.Empty(control.History);
    }

    [Fact]
    public void Only_push_and_in_app_have_a_control()
    {
        var email = CampaignChannelControl.Open(Tenant, CampaignChannel.Email, Now);

        Assert.True(email.IsFailure);
        Assert.Equal(CampaignChannelControlErrors.ChannelNotControlled, email.Error);
    }

    [Fact]
    public void The_six_states_are_the_ones_of_the_spec()
    {
        Assert.Equal(
            [
                CampaignChannelState.Available,
                CampaignChannelState.ApproachingLimit,
                CampaignChannelState.LimitReached,
                CampaignChannelState.TemporarilyThrottled,
                CampaignChannelState.SuspendedForAbuse,
                CampaignChannelState.AdministrativelyDisabled,
            ],
            Enum.GetValues<CampaignChannelState>()
        );
    }

    [Fact]
    public void A_throttle_blocks_until_it_expires_and_then_the_channel_is_available_again()
    {
        var control = NewPush();

        var throttled = control.Throttle(Reason(), Now.AddHours(24), ChannelControlActor.PlatformAdmin(Admin), Now);

        Assert.True(throttled.IsSuccess);
        Assert.Equal(CampaignChannelState.TemporarilyThrottled, control.EffectiveState(Now));
        Assert.True(control.BlocksNewRuns(Now.AddHours(23)));
        Assert.Equal(CampaignChannelState.Available, control.EffectiveState(Now.AddHours(24)));
        Assert.False(control.BlocksNewRuns(Now.AddHours(24)));
    }

    [Fact]
    public void A_throttle_needs_a_future_end()
    {
        var control = NewPush();

        var throttled = control.Throttle(Reason(), Now, ChannelControlActor.PlatformAdmin(Admin), Now);

        Assert.Equal(CampaignChannelControlErrors.ThrottleEndInPast, throttled.Error);
        Assert.Equal(CampaignChannelState.Available, control.State);
    }

    [Fact]
    public void Suspension_and_administrative_disable_block_with_no_end()
    {
        var suspended = NewPush();
        var disabled = NewPush();

        suspended.SuspendForAbuse(Reason("abuse"), ChannelControlActor.PlatformAdmin(Admin), Now);
        disabled.DisableAdministratively(Reason("office_request"), ChannelControlActor.PlatformAdmin(Admin), Now);

        Assert.Equal(CampaignChannelState.SuspendedForAbuse, suspended.EffectiveState(Now.AddYears(1)));
        Assert.Equal(CampaignChannelState.AdministrativelyDisabled, disabled.EffectiveState(Now.AddYears(1)));
        Assert.Null(suspended.BlockedUntilUtc);
        Assert.True(disabled.BlocksNewRuns(Now.AddYears(1)));
    }

    [Fact]
    public void A_suspended_channel_cannot_be_softened_to_a_throttle()
    {
        var control = NewPush();
        control.SuspendForAbuse(Reason("abuse"), ChannelControlActor.PlatformAdmin(Admin), Now);

        var throttled = control.Throttle(Reason(), Now.AddHours(24), ChannelControlActor.System, Now);

        Assert.Equal(CampaignChannelControlErrors.InvalidTransition, throttled.Error);
        Assert.Equal(CampaignChannelState.SuspendedForAbuse, control.State);
    }

    [Fact]
    public void Recovery_needs_a_reason_and_records_who_and_why()
    {
        var control = NewPush();
        control.DisableAdministratively(Reason("complaint"), ChannelControlActor.PlatformAdmin(Admin), Now);

        var missing = ChannelControlReason.Create("  ", "note only");
        var recovered = control.Recover(Reason("review_passed"), ChannelControlActor.PlatformAdmin(Admin), Now);

        Assert.Equal(CampaignChannelControlErrors.ReasonRequired, missing.Error);
        Assert.True(recovered.IsSuccess);
        Assert.Equal(CampaignChannelState.Available, control.State);
        Assert.Null(control.BlockedUntilUtc);
        Assert.Equal("review_passed", control.ReasonCode);
        Assert.Equal(Admin.ToString("D"), control.SetBy);
    }

    [Fact]
    public void Recovering_an_available_channel_is_rejected()
    {
        var control = NewPush();

        var recovered = control.Recover(Reason(), ChannelControlActor.PlatformAdmin(Admin), Now);

        Assert.Equal(CampaignChannelControlErrors.NotBlocked, recovered.Error);
        Assert.Empty(control.History);
    }

    [Fact]
    public void Every_transition_lands_in_the_history_with_its_actor()
    {
        var control = NewPush();
        var runId = Guid.NewGuid();

        control.ApplyInvalidTokenSignal(runId, Now);
        control.Recover(Reason("false_alarm"), ChannelControlActor.PlatformAdmin(Admin), Now.AddHours(1));
        control.DisableAdministratively(Reason("complaint"), ChannelControlActor.PlatformAdmin(Admin), Now.AddHours(2));

        var history = control.History.ToList();
        Assert.Equal(3, history.Count);
        Assert.Equal(
            (CampaignChannelState.Available, CampaignChannelState.TemporarilyThrottled, "System", runId),
            (history[0].FromState, history[0].ToState, history[0].SetBy, history[0].RunId!.Value)
        );
        Assert.Equal(CampaignChannelState.Available, history[1].ToState);
        Assert.Equal("false_alarm", history[1].ReasonCode);
        Assert.Equal(CampaignChannelState.AdministrativelyDisabled, history[2].ToState);
        Assert.Equal(Admin.ToString("D"), history[2].SetBy);
        Assert.All(history, entry => Assert.Equal(Tenant, entry.TenantId));
    }
}
