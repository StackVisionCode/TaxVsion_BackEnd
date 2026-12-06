using TaxVision.Subscription.Domain.Catalog;

namespace TaxVision.Subscription.Tests.Domain;

public sealed class CapabilityAvailabilityTests
{
    private static readonly Guid Actor = Guid.NewGuid();
    private static readonly DateTime Now = new(2026, 12, 5, 12, 0, 0, DateTimeKind.Utc);

    [Fact]
    public void Pausing_marks_the_capability_coming_soon()
    {
        var capability = CapabilityAvailability.PauseNew("access.crm_mobile", "App not finished", Actor, Now).Value;

        Assert.Equal("access.crm_mobile", capability.Key);
        Assert.Equal(CapabilityStatus.ComingSoon, capability.Status);
        Assert.True(capability.IsPaused);
        Assert.Equal(Now, capability.PausedAtUtc);
        Assert.Equal("App not finished", capability.Reason);
        Assert.Equal(Actor, capability.UpdatedBy);
    }

    [Fact]
    public void A_paused_capability_cannot_be_paused_again()
    {
        var capability = CapabilityAvailability.PauseNew("access.crm_mobile", "App not finished", Actor, Now).Value;

        var again = capability.Pause("Again", Actor, Now.AddHours(1));

        Assert.True(again.IsFailure);
        Assert.Equal(CapabilityAvailability.AlreadyPausedCode, again.Error.Code);
    }

    [Fact]
    public void Resuming_makes_it_available_and_clears_the_pause_date()
    {
        var capability = CapabilityAvailability.PauseNew("access.crm_mobile", "App not finished", Actor, Now).Value;

        var resumed = capability.Resume("App released", Actor, Now.AddDays(30));

        Assert.True(resumed.IsSuccess);
        Assert.Equal(CapabilityStatus.Available, capability.Status);
        Assert.False(capability.IsPaused);
        Assert.Null(capability.PausedAtUtc);
        Assert.Equal("App released", capability.Reason);
        Assert.Equal(Now.AddDays(30), capability.UpdatedAtUtc);
    }

    [Fact]
    public void Only_a_paused_capability_can_be_resumed()
    {
        var capability = CapabilityAvailability.PauseNew("access.crm_mobile", "App not finished", Actor, Now).Value;
        capability.Resume("App released", Actor, Now.AddDays(1));

        var again = capability.Resume("Again", Actor, Now.AddDays(2));

        Assert.True(again.IsFailure);
        Assert.Equal(CapabilityAvailability.NotPausedCode, again.Error.Code);
    }

    [Fact]
    public void A_resumed_capability_can_be_paused_again()
    {
        var capability = CapabilityAvailability.PauseNew("access.crm_mobile", "App not finished", Actor, Now).Value;
        capability.Resume("App released", Actor, Now.AddDays(1));

        var paused = capability.Pause("Found a bug", Actor, Now.AddDays(2));

        Assert.True(paused.IsSuccess);
        Assert.Equal(Now.AddDays(2), capability.PausedAtUtc);
    }

    [Theory]
    [InlineData("")]
    [InlineData("  ")]
    public void The_key_is_required(string key)
    {
        var created = CapabilityAvailability.PauseNew(key, "Reason", Actor, Now);

        Assert.True(created.IsFailure);
        Assert.Equal("Capability.InvalidKey", created.Error.Code);
    }
}
