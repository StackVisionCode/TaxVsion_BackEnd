using TaxVision.Signature.Domain.Quota;

namespace TaxVision.Signature.Tests.Quota;

/// <summary>
/// Interruptor de la cuota de firmas en la base: arranca midiendo y cada cambio es un método con nombre, con motivo,
/// actor, historial y evento.
/// </summary>
public sealed class SignatureQuotaPolicyTests
{
    private static readonly DateTime Now = new(2026, 11, 30, 12, 0, 0, DateTimeKind.Utc);
    private static readonly Guid Admin = Guid.NewGuid();

    [Fact]
    public void The_default_policy_measures()
    {
        var policy = SignatureQuotaPolicy.CreateDefault(Now);

        Assert.Equal(SignatureQuotaMode.Measure, policy.Mode);
        Assert.Equal(SignatureQuotaPolicy.GlobalId, policy.Id);
        Assert.Empty(policy.Changes);
    }

    [Fact]
    public void Enforcing_needs_a_reason_and_records_before_after_actor_and_event()
    {
        var policy = SignatureQuotaPolicy.CreateDefault(Now);

        var missing = policy.StartEnforcing("  ", Admin, Now);
        var enforced = policy.StartEnforcing("Plans are live", Admin, Now.AddMinutes(1));

        Assert.Equal(SignatureQuotaPolicyErrors.ReasonRequired, missing.Error);
        Assert.True(enforced.IsSuccess);
        Assert.Equal(SignatureQuotaMode.Enforce, policy.Mode);
        Assert.Equal((Admin, Now.AddMinutes(1)), (policy.UpdatedBy, policy.UpdatedAtUtc));
        var entry = Assert.Single(policy.Changes);
        Assert.Equal(
            ("Mode", "Measure", "Enforce", "Plans are live", Admin),
            (entry.Setting, entry.Before, entry.After, entry.Reason, entry.ChangedBy)
        );
        var evt = Assert.IsType<SignatureQuotaPolicyChangedDomainEvent>(Assert.Single(policy.DomainEvents));
        Assert.Equal(("Measure", "Enforce"), (evt.Before, evt.After));
    }

    [Fact]
    public void The_same_mode_again_is_a_no_change_without_history()
    {
        var policy = SignatureQuotaPolicy.CreateDefault(Now);

        var again = policy.BackToMeasuring("Already measuring", Admin, Now);

        Assert.Equal(SignatureQuotaPolicyErrors.NoChange, again.Error);
        Assert.Empty(policy.Changes);
        Assert.Empty(policy.DomainEvents);
    }

    [Fact]
    public void Turning_off_needs_an_actor_and_a_short_reason()
    {
        var policy = SignatureQuotaPolicy.CreateDefault(Now);

        var anonymous = policy.TurnOff("Incident", Guid.Empty, Now);
        var tooLong = policy.TurnOff(new string('x', SignatureQuotaPolicy.MaxReasonLength + 1), Admin, Now);
        var off = policy.TurnOff("Ledger incident", Admin, Now);

        Assert.Equal(SignatureQuotaPolicyErrors.ActorRequired, anonymous.Error);
        Assert.Equal(SignatureQuotaPolicyErrors.ReasonTooLong, tooLong.Error);
        Assert.True(off.IsSuccess);
        Assert.Equal(SignatureQuotaMode.Off, policy.Mode);
    }
}
