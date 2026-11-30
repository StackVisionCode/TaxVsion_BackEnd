using TaxVision.Auth.Domain.ApplicationAccess;

namespace TaxVision.Auth.Tests.Domain;

/// <summary>Interruptor del acceso por aplicación: arranca en Enforce; cada cambio pide motivo y deja historial.</summary>
public sealed class PlatformApplicationAccessPolicyTests
{
    private static readonly DateTime Now = new(2026, 11, 30, 12, 0, 0, DateTimeKind.Utc);
    private static readonly Guid Admin = Guid.NewGuid();

    [Fact]
    public void The_default_policy_enforces()
    {
        Assert.Equal(ApplicationAccessMode.Enforce, PlatformApplicationAccessPolicy.CreateDefault(Now).Mode);
    }

    [Fact]
    public void Each_change_records_the_history_and_an_event()
    {
        var policy = PlatformApplicationAccessPolicy.CreateDefault(Now);

        var result = policy.StartMeasuring("Reviewing the audit first", Admin, Now);

        Assert.True(result.IsSuccess);
        Assert.Equal(ApplicationAccessMode.Measure, policy.Mode);
        var change = Assert.Single(policy.Changes);
        Assert.Equal("Enforce", change.Before);
        Assert.Equal("Measure", change.After);
        Assert.Equal("Reviewing the audit first", change.Reason);
        Assert.Equal(Admin, change.ChangedBy);
        Assert.IsType<PlatformApplicationAccessPolicyChangedDomainEvent>(Assert.Single(policy.DomainEvents));
    }

    [Fact]
    public void A_change_without_reason_is_refused()
    {
        var policy = PlatformApplicationAccessPolicy.CreateDefault(Now);

        var result = policy.TurnOff("  ", Admin, Now);

        Assert.Equal(PlatformApplicationAccessPolicyErrors.ReasonRequired, result.Error);
        Assert.Equal(ApplicationAccessMode.Enforce, policy.Mode);
        Assert.Empty(policy.Changes);
    }

    [Fact]
    public void Setting_the_same_mode_is_refused()
    {
        var policy = PlatformApplicationAccessPolicy.CreateDefault(Now);

        var result = policy.StartEnforcing("Again", Admin, Now);

        Assert.Equal(PlatformApplicationAccessPolicyErrors.NoChange, result.Error);
    }
}
