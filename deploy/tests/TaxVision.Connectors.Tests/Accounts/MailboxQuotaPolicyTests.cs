using TaxVision.Connectors.Domain.Accounts;

namespace TaxVision.Connectors.Tests.Accounts;

/// <summary>
/// Interruptor del tope de buzones en la base: arranca haciendo cumplir y cada cambio es un método con nombre, con motivo,
/// actor, historial y evento.
/// </summary>
public sealed class MailboxQuotaPolicyTests
{
    private static readonly DateTime Now = new(2026, 11, 30, 12, 0, 0, DateTimeKind.Utc);
    private static readonly Guid Admin = Guid.NewGuid();

    [Fact]
    public void The_default_policy_enforces()
    {
        var policy = MailboxQuotaPolicy.CreateDefault(Now);

        Assert.Equal(MailboxCapacityMode.Enforce, policy.Mode);
        Assert.Equal(MailboxQuotaPolicy.GlobalId, policy.Id);
        Assert.Empty(policy.Changes);
    }

    [Fact]
    public void Measuring_needs_a_reason_and_records_before_after_actor_and_event()
    {
        var policy = MailboxQuotaPolicy.CreateDefault(Now);

        var missing = policy.BackToMeasuring("", Admin, Now);
        var measured = policy.BackToMeasuring("Back to measuring", Admin, Now);

        Assert.Equal(MailboxQuotaPolicyErrors.ReasonRequired, missing.Error);
        Assert.True(measured.IsSuccess);
        Assert.Equal(MailboxCapacityMode.Measure, policy.Mode);
        var entry = Assert.Single(policy.Changes);
        Assert.Equal(
            ("Mode", "Enforce", "Measure", "Back to measuring", Admin),
            (entry.Setting, entry.Before, entry.After, entry.Reason, entry.ChangedBy)
        );
        var evt = Assert.IsType<MailboxQuotaPolicyChangedDomainEvent>(Assert.Single(policy.DomainEvents));
        Assert.Equal(("Enforce", "Measure"), (evt.Before, evt.After));
    }

    [Fact]
    public void The_same_mode_again_is_a_no_change_without_history()
    {
        var policy = MailboxQuotaPolicy.CreateDefault(Now);

        var again = policy.StartEnforcing("Already enforcing", Admin, Now);

        Assert.Equal(MailboxQuotaPolicyErrors.NoChange, again.Error);
        Assert.Empty(policy.Changes);
    }

    [Fact]
    public void Turning_off_needs_an_actor_and_a_short_reason()
    {
        var policy = MailboxQuotaPolicy.CreateDefault(Now);

        var anonymous = policy.TurnOff("Incident", Guid.Empty, Now);
        var tooLong = policy.TurnOff(new string('x', MailboxQuotaPolicy.MaxReasonLength + 1), Admin, Now);
        var off = policy.TurnOff("Ledger incident", Admin, Now);

        Assert.Equal(MailboxQuotaPolicyErrors.ActorRequired, anonymous.Error);
        Assert.Equal(MailboxQuotaPolicyErrors.ReasonTooLong, tooLong.Error);
        Assert.True(off.IsSuccess);
        Assert.Equal(MailboxCapacityMode.Off, policy.Mode);
    }
}
