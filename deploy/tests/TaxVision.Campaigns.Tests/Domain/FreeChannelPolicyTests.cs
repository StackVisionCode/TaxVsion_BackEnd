using BuildingBlocks.TimeZones;
using TaxVision.Campaigns.Domain.Campaigns;
using TaxVision.Campaigns.Domain.FreeChannels;
using TaxVision.Campaigns.Domain.Scheduling;

namespace TaxVision.Campaigns.Tests.Domain;

/// <summary>
/// Política de plataforma de Push e In-App: valores iniciales aprobados, límites duros en los objetos de valor y un
/// método con nombre por cambio, con motivo, actor, evento e historial.
/// </summary>
public sealed class FreeChannelPolicyTests
{
    private static readonly DateTime Now = new(2026, 11, 29, 12, 0, 0, DateTimeKind.Utc);
    private static readonly Guid Admin = Guid.NewGuid();

    [Fact]
    public void The_default_policy_has_the_approved_values_and_measures()
    {
        var limits = FreeChannelPolicy.CreateDefault(Now).Limits;

        Assert.Equal(FreeChannelsMode.Measure, limits.Mode);
        Assert.Equal((1, 3), (limits.PushCap.PerDay, limits.PushCap.PerSevenDays));
        Assert.Equal((2, 7), (limits.InAppCap.PerDay, limits.InAppCap.PerSevenDays));
        Assert.Equal(
            (new TimeOnly(21, 0), new TimeOnly(8, 0)),
            (limits.PushQuietHours.Starts, limits.PushQuietHours.Ends)
        );
        Assert.Equal(TimeSpan.FromHours(24), limits.MinimumRecurrence.Interval);
        Assert.Equal(TimeSpan.FromDays(30), limits.DeviceFreshness.MaxIdle);
        Assert.False(limits.InvalidTokenSignalEnabled);
        Assert.Equal(FreeChannelPolicy.GlobalId, FreeChannelPolicy.CreateDefault(Now).Id);
    }

    [Theory]
    [InlineData(0, 3)]
    [InlineData(-1, 3)]
    [InlineData(2, 1)] // 7 días menos que un día
    [InlineData(11, 20)]
    [InlineData(1, 51)]
    public void A_frequency_cap_out_of_range_is_rejected(int perDay, int perSevenDays)
    {
        var cap = FrequencyCap.Create(perDay, perSevenDays);

        Assert.Equal(FreeChannelPolicyErrors.FrequencyCapOutOfRange, cap.Error);
    }

    [Theory]
    [InlineData(21, 0, 21, 0)] // vacía
    [InlineData(8, 0, 7, 0)] // 23 h: más de 14
    [InlineData(21, 30, 21, 45)] // menos de 1 h
    public void A_quiet_hours_window_out_of_range_is_rejected(int sh, int sm, int eh, int em)
    {
        var window = QuietHoursWindow.Create(new TimeOnly(sh, sm), new TimeOnly(eh, em));

        Assert.Equal(FreeChannelPolicyErrors.QuietHoursOutOfRange, window.Error);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-24)]
    [InlineData(169)]
    public void A_minimum_recurrence_out_of_range_is_rejected(int hours)
    {
        Assert.Equal(FreeChannelPolicyErrors.MinimumRecurrenceOutOfRange, MinimumRecurrence.FromHours(hours).Error);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(91)]
    public void A_device_freshness_out_of_range_is_rejected(int days)
    {
        Assert.Equal(FreeChannelPolicyErrors.DeviceFreshnessOutOfRange, DeviceFreshness.FromDays(days).Error);
    }

    [Fact]
    public void Changing_the_push_cap_needs_a_reason_and_records_before_after_actor_and_event()
    {
        var policy = FreeChannelPolicy.CreateDefault(Now);
        var cap = FrequencyCap.Create(2, 5).Value;

        var missing = policy.ChangePushFrequencyCap(cap, "  ", Admin, Now);
        var changed = policy.ChangePushFrequencyCap(cap, "Season reminders", Admin, Now.AddMinutes(1));

        Assert.Equal(FreeChannelPolicyErrors.ReasonRequired, missing.Error);
        Assert.True(changed.IsSuccess);
        Assert.Equal(cap, policy.Limits.PushCap);
        Assert.Equal(Admin, policy.UpdatedBy);
        var entry = Assert.Single(policy.Changes);
        Assert.Equal(
            ("PushFrequencyCap", "1/day, 3/7 days", "2/day, 5/7 days", "Season reminders", Admin),
            (entry.Setting, entry.Before, entry.After, entry.Reason, entry.ChangedBy)
        );
        var evt = Assert.IsType<FreeChannelPolicyChangedDomainEvent>(Assert.Single(policy.DomainEvents));
        Assert.Equal("PushFrequencyCap", evt.Setting);
    }

    [Fact]
    public void Setting_the_same_value_again_is_rejected_without_history()
    {
        var policy = FreeChannelPolicy.CreateDefault(Now);

        var same = policy.ChangeDeviceFreshness(DeviceFreshness.FromDays(30).Value, "No-op", Admin, Now);

        Assert.Equal(FreeChannelPolicyErrors.NoChange, same.Error);
        Assert.Empty(policy.Changes);
    }

    [Fact]
    public void Enforcing_and_measuring_are_named_transitions()
    {
        var policy = FreeChannelPolicy.CreateDefault(Now);

        var again = policy.BackToMeasuring("Already measuring", Admin, Now);
        policy.StartEnforcing("A week without false blocks", Admin, Now);

        Assert.Equal(FreeChannelPolicyErrors.NoChange, again.Error);
        Assert.Equal(FreeChannelsMode.Enforce, policy.Limits.Mode);
        Assert.Equal(
            ("Mode", "Measure", "Enforce"),
            (policy.Changes.Single().Setting, policy.Changes.Single().Before, policy.Changes.Single().After)
        );
    }

    [Fact]
    public void The_invalid_token_signal_can_be_switched_on_and_off_with_a_reason()
    {
        var policy = FreeChannelPolicy.CreateDefault(Now);

        policy.EnableInvalidTokenSignal("Season reviewed", Admin, Now);
        Assert.True(policy.Limits.InvalidTokenSignalEnabled);
        policy.DisableInvalidTokenSignal("False positives", Admin, Now);

        Assert.False(policy.Limits.InvalidTokenSignalEnabled);
        Assert.Equal(2, policy.Changes.Count);
    }

    [Fact]
    public void The_default_policy_has_push_and_in_app_switched_on()
    {
        var limits = FreeChannelPolicy.CreateDefault(Now).Limits;

        Assert.True(limits.PushEnabled);
        Assert.True(limits.InAppEnabled);
        Assert.True(limits.IsChannelEnabled(CampaignChannel.Push));
        Assert.True(limits.IsChannelEnabled(CampaignChannel.InApp));
        Assert.True(limits.IsChannelEnabled(CampaignChannel.Email));
    }

    [Fact]
    public void Switching_push_off_needs_a_reason_and_records_history_and_event()
    {
        var policy = FreeChannelPolicy.CreateDefault(Now);

        var missing = policy.DisablePush(" ", Admin, Now);
        var disabled = policy.DisablePush("Pause push", Admin, Now);

        Assert.Equal(FreeChannelPolicyErrors.ReasonRequired, missing.Error);
        Assert.True(disabled.IsSuccess);
        Assert.False(policy.Limits.PushEnabled);
        var entry = Assert.Single(policy.Changes);
        Assert.Equal(
            ("PushChannel", "On", "Off", "Pause push"),
            (entry.Setting, entry.Before, entry.After, entry.Reason)
        );
        var evt = Assert.IsType<FreeChannelPolicyChangedDomainEvent>(Assert.Single(policy.DomainEvents));
        Assert.Equal("PushChannel", evt.Setting);
    }

    [Fact]
    public void In_app_switches_are_named_transitions_without_no_op_history()
    {
        var policy = FreeChannelPolicy.CreateDefault(Now);

        var again = policy.EnableInApp("Already on", Admin, Now);
        policy.DisableInApp("Pause in-app", Admin, Now);
        policy.EnablePush("Keep push on", Admin, Now);
        policy.EnableInApp("Resume in-app", Admin, Now);

        Assert.Equal(FreeChannelPolicyErrors.NoChange, again.Error);
        Assert.True(policy.Limits.InAppEnabled);
        Assert.Equal(["InAppChannel", "InAppChannel"], policy.Changes.Select(c => c.Setting));
    }

    [Fact]
    public void The_quiet_hours_window_defers_inside_it_in_the_office_zone()
    {
        var zone = ResolvedTimeZone.Resolve("America/New_York");
        var window = QuietHoursWindow.Create(new TimeOnly(22, 0), new TimeOnly(7, 0)).Value;

        // 21:30 en Nueva York (02:30Z) queda fuera de 22:00–07:00; 23:00 (04:00Z) espera a las 07:00 (12:00Z).
        Assert.Null(window.NextOpening(new DateTime(2026, 11, 19, 2, 30, 0, DateTimeKind.Utc), zone));
        Assert.Equal(
            new DateTime(2026, 11, 19, 12, 0, 0, DateTimeKind.Utc),
            window.NextOpening(new DateTime(2026, 11, 19, 4, 0, 0, DateTimeKind.Utc), zone)
        );
    }

    [Fact]
    public void The_minimum_recurrence_applies_only_to_free_channels()
    {
        var twelveHours = MinimumRecurrence.FromHours(12).Value;

        Assert.False(twelveHours.IsViolatedBy(RecurrenceFrequency.Custom, 12 * 60, CampaignChannel.Push));
        Assert.True(twelveHours.IsViolatedBy(RecurrenceFrequency.Hourly, null, CampaignChannel.InApp));
        Assert.False(twelveHours.IsViolatedBy(RecurrenceFrequency.Hourly, null, CampaignChannel.Email));
    }
}
