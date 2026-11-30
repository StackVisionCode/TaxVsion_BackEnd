using TaxVision.Mobile.Domain.Access;

namespace TaxVision.Mobile.Tests.Domain;

/// <summary>Interruptor de plataforma del acceso a la app: arranca en Enforce y cada cambio deja motivo e historial.</summary>
public sealed class MobileAppAccessPolicyTests
{
    private static readonly DateTime Now = new(2026, 11, 30, 12, 0, 0, DateTimeKind.Utc);
    private static readonly Guid Admin = Guid.NewGuid();

    [Fact]
    public void The_default_mode_is_enforce()
    {
        Assert.Equal(MobileAppAccessMode.Enforce, MobileAppAccessPolicy.CreateDefault(Now).Mode);
    }

    [Fact]
    public void Each_change_leaves_history_and_a_domain_event()
    {
        var policy = MobileAppAccessPolicy.CreateDefault(Now);

        var result = policy.StartMeasuring("Review before enforcing", Admin, Now.AddHours(1));

        Assert.True(result.IsSuccess);
        Assert.Equal(MobileAppAccessMode.Measure, policy.Mode);
        var change = Assert.Single(policy.Changes);
        Assert.Equal("Enforce", change.Before);
        Assert.Equal("Measure", change.After);
        Assert.Equal("Review before enforcing", change.Reason);
        Assert.IsType<MobileAppAccessPolicyChangedDomainEvent>(Assert.Single(policy.DomainEvents));
    }

    [Fact]
    public void A_change_needs_a_reason_and_an_actor()
    {
        var policy = MobileAppAccessPolicy.CreateDefault(Now);

        Assert.Equal(MobileAppAccessPolicyErrors.ReasonRequired, policy.TurnOff(" ", Admin, Now).Error);
        Assert.Equal(MobileAppAccessPolicyErrors.ActorRequired, policy.TurnOff("Incident", Guid.Empty, Now).Error);
        Assert.Equal(MobileAppAccessMode.Enforce, policy.Mode);
        Assert.Empty(policy.Changes);
    }

    [Fact]
    public void The_same_mode_is_not_a_change()
    {
        var policy = MobileAppAccessPolicy.CreateDefault(Now);

        Assert.Equal(MobileAppAccessPolicyErrors.NoChange, policy.StartEnforcing("Again", Admin, Now).Error);
    }
}
