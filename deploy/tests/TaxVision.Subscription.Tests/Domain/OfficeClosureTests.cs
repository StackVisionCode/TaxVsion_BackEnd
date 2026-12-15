using TaxVision.Subscription.Domain.Subscriptions;
using TaxVision.Subscription.Domain.ValueObjects;
using static TaxVision.Subscription.Tests.TestDoubles.CommercialCatalogFixture;

namespace TaxVision.Subscription.Tests.Domain;

/// <summary>
/// CP-03 (D-12): si la oficina cancela o lleva 30 días sin pagar, tiene 90 días para exportar, con avisos a 30, 7 y 1
/// día del cierre; después se pide el cierre. Una oficina que volvió a pagar no se cierra. La prueba gratuita que vence
/// sin pago no es impago (D-78): 30 días, con avisos a 7 y 1 día.
/// </summary>
public sealed class OfficeClosureTests
{
    private static readonly OfficeClosurePolicy Policy = new(UnpaidGraceDays: 30, ExportWindowDays: 90);
    private static readonly DateTime Now = new(2027, 3, 1, 12, 0, 0, DateTimeKind.Utc);

    [Fact]
    public void An_office_cancelled_91_days_ago_is_closed()
    {
        var office = Cancelled(daysAgo: 91);

        var step = office.AdvanceOfficeClosure(Now, Policy);

        Assert.Equal(OfficeClosureStepKind.Close, step.Kind);
        Assert.Equal(OfficeClosureCauses.Cancelled, step.Cause);
        Assert.Equal(OfficeClosureStepKind.None, office.AdvanceOfficeClosure(Now.AddDays(1), Policy).Kind);
    }

    [Fact]
    public void Each_notice_goes_out_once_at_30_7_and_1_days_before_closing()
    {
        var office = Cancelled(daysAgo: 0);
        var closesAt = Now.AddDays(90);

        Assert.Equal(OfficeClosureStepKind.None, office.AdvanceOfficeClosure(Now, Policy).Kind);
        var sent = new List<int>();
        for (var day = Now; day < closesAt; day = day.AddHours(6))
            if (office.AdvanceOfficeClosure(day, Policy) is { Kind: OfficeClosureStepKind.Notice } notice)
            {
                Assert.Equal(closesAt, notice.ClosesAtUtc);
                sent.Add(notice.DaysBefore!.Value);
            }

        Assert.Equal([30, 7, 1], sent);
        Assert.Equal(OfficeClosureStepKind.Close, office.AdvanceOfficeClosure(closesAt, Policy).Kind);
    }

    [Fact]
    public void A_late_first_pass_sends_only_the_closest_notice()
    {
        var office = Cancelled(daysAgo: 85);

        var step = office.AdvanceOfficeClosure(Now, Policy);

        Assert.Equal((OfficeClosureStepKind.Notice, 7), (step.Kind, step.DaysBefore));
        Assert.Equal(OfficeClosureStepKind.None, office.AdvanceOfficeClosure(Now.AddHours(6), Policy).Kind);
    }

    [Fact]
    public void Unpaid_offices_get_the_export_window_after_30_days_without_paying()
    {
        var office = PastDue(periodEndedDaysAgo: 30 + 90);

        var step = office.AdvanceOfficeClosure(Now, Policy);

        Assert.Equal((OfficeClosureStepKind.Close, OfficeClosureCauses.NonPayment), (step.Kind, step.Cause));
        Assert.Equal(office.CurrentPeriodEndUtc.AddDays(120), step.ClosesAtUtc);
    }

    [Fact]
    public void An_office_that_paid_again_is_not_closed()
    {
        var office = PastDue(periodEndedDaysAgo: 100);
        Assert.Equal(OfficeClosureStepKind.Notice, office.AdvanceOfficeClosure(Now, Policy).Kind);

        office.ReactivateAfterSelfServicePayment(Now, Now.AddDays(30), Guid.Empty, Now);

        Assert.Equal(OfficeClosureStepKind.None, office.AdvanceOfficeClosure(Now.AddDays(30), Policy).Kind);
        Assert.Null(office.ClosureDueAtUtc);
        Assert.Null(office.ClosureRequestedAtUtc);
    }

    [Fact]
    public void Offices_suspended_by_taxoffix_or_closed_by_it_are_left_alone()
    {
        var suspended = Active(Now.AddDays(-200));
        suspended.SuspendForPolicyViolation("Terms violation", Guid.Empty, Now.AddDays(-150));
        var closed = Active(Now.AddDays(-200));
        closed.CancelImmediately(TenantSubscription.TenantClosedReason, Guid.Empty, Now.AddDays(-150));

        Assert.Equal(OfficeClosureStepKind.None, suspended.AdvanceOfficeClosure(Now, Policy).Kind);
        Assert.Equal(OfficeClosureStepKind.None, closed.AdvanceOfficeClosure(Now, Policy).Kind);
    }

    [Fact]
    public void The_window_follows_the_settings()
    {
        var office = Cancelled(daysAgo: 20);

        var step = office.AdvanceOfficeClosure(Now, new OfficeClosurePolicy(UnpaidGraceDays: 30, ExportWindowDays: 45));

        Assert.Equal((OfficeClosureStepKind.Notice, 30), (step.Kind, step.DaysBefore));
        Assert.Equal(Now.AddDays(25), step.ClosesAtUtc);
    }

    [Fact]
    public void An_expired_trial_is_not_unpaid_and_closes_30_days_after_the_trial_ended()
    {
        var office = ExpiredTrial(endedDaysAgo: 30);

        var step = office.AdvanceOfficeClosure(Now, Policy);

        Assert.Equal((OfficeClosureStepKind.Close, OfficeClosureCauses.TrialExpired), (step.Kind, step.Cause));
        Assert.Equal(office.TrialEndsAtUtc!.Value.AddDays(30), step.ClosesAtUtc);
    }

    [Fact]
    public void An_expired_trial_gets_notices_only_7_and_1_days_before_closing()
    {
        var office = ExpiredTrial(endedDaysAgo: 0);
        var closesAt = office.TrialEndsAtUtc!.Value.AddDays(30);

        var sent = new List<int>();
        for (var day = Now; day < closesAt; day = day.AddHours(6))
            if (office.AdvanceOfficeClosure(day, Policy) is { Kind: OfficeClosureStepKind.Notice } notice)
            {
                Assert.Equal(OfficeClosureCauses.TrialExpired, notice.Cause);
                sent.Add(notice.DaysBefore!.Value);
            }

        Assert.Equal([7, 1], sent);
        Assert.Equal(OfficeClosureStepKind.Close, office.AdvanceOfficeClosure(closesAt, Policy).Kind);
    }

    [Fact]
    public void The_trial_window_follows_the_settings()
    {
        var office = ExpiredTrial(endedDaysAgo: 10);

        var step = office.AdvanceOfficeClosure(Now, Policy with { TrialExportWindowDays = 15 });

        Assert.Equal((OfficeClosureStepKind.Notice, 7), (step.Kind, step.DaysBefore));
        Assert.Equal(office.TrialEndsAtUtc!.Value.AddDays(15), step.ClosesAtUtc);
    }

    [Fact]
    public void While_the_office_waits_for_its_export_it_is_neither_warned_nor_closed()
    {
        var office = Cancelled(daysAgo: 85);
        Assert.True(office.ApplyExportRequestState(Now, null, null, Now));

        Assert.Equal(OfficeClosureStepKind.None, office.AdvanceOfficeClosure(Now, Policy).Kind);
        Assert.Equal(OfficeClosureStepKind.None, office.AdvanceOfficeClosure(Now.AddDays(60), Policy).Kind);
        Assert.Null(office.ClosureRequestedAtUtc);
    }

    [Fact]
    public void The_answer_moves_the_closing_date_by_the_time_waited()
    {
        var office = Cancelled(daysAgo: 85);
        office.ApplyExportRequestState(Now, null, null, Now);
        var answeredAt = Now.AddDays(20);

        Assert.True(office.ApplyExportRequestState(Now, answeredAt, null, answeredAt));

        var step = office.AdvanceOfficeClosure(answeredAt, Policy);
        Assert.Equal(Now.AddDays(25), step.ClosesAtUtc);
        Assert.Equal(OfficeClosureStepKind.Close, office.AdvanceOfficeClosure(Now.AddDays(25), Policy).Kind);
    }

    [Fact]
    public void An_office_never_closes_before_its_downloads_end()
    {
        var office = Cancelled(daysAgo: 89);
        office.ApplyExportRequestState(Now, null, null, Now);
        var answeredAt = Now.AddHours(1);
        office.ApplyExportRequestState(Now, answeredAt, answeredAt.AddDays(7), answeredAt);

        Assert.NotEqual(OfficeClosureStepKind.Close, office.AdvanceOfficeClosure(Now.AddDays(5), Policy).Kind);
        Assert.Equal(answeredAt.AddDays(7), office.ClosureDueAtUtc);
    }

    [Fact]
    public void Repeated_and_late_export_events_change_nothing()
    {
        var office = Cancelled(daysAgo: 10);
        office.ApplyExportRequestState(Now, null, null, Now);
        office.ApplyExportRequestState(Now, Now.AddDays(1), null, Now.AddDays(1));

        Assert.False(office.ApplyExportRequestState(Now, Now.AddDays(1), null, Now.AddDays(2)));
        Assert.False(office.ApplyExportRequestState(Now, null, null, Now.AddDays(2)));
        Assert.False(office.ApplyExportRequestState(Now.AddDays(-5), null, null, Now.AddDays(2)));
        Assert.Equal(TimeSpan.FromDays(1).TotalSeconds, office.ClosurePausedSeconds);
        Assert.False(office.IsExportRequestPending);
    }

    [Fact]
    public void The_time_waited_does_not_carry_over_after_paying()
    {
        var office = PastDue(periodEndedDaysAgo: 100);
        office.ApplyExportRequestState(Now, null, null, Now);
        office.ReactivateAfterSelfServicePayment(Now, Now.AddDays(30), Guid.Empty, Now.AddDays(10));
        office.ApplyExportRequestState(Now, Now.AddDays(10), null, Now.AddDays(10));

        Assert.Equal(0, office.ClosurePausedSeconds);
        Assert.False(office.IsExportRequestPending);
    }

    private static TenantSubscription ExpiredTrial(int endedDaysAgo)
    {
        var plan = Plan("pro");
        var start = Now.AddDays(-endedDaysAgo - 14);
        var office = TenantSubscription
            .StartTrial(Guid.NewGuid(), plan, plan.GetPublishedVersion()!, 14, Guid.Empty, start)
            .Value;
        office.ExpireTrialWithoutConversion(Guid.Empty, Now.AddDays(-endedDaysAgo));
        office.ClearDomainEvents();
        return office;
    }

    private static TenantSubscription PastDue(int periodEndedDaysAgo)
    {
        var office = Active(Now.AddDays(-periodEndedDaysAgo - 30));
        office.MarkPastDueBecauseRenewalFailed("card_declined", Guid.Empty, Now.AddDays(-periodEndedDaysAgo));
        office.ClearDomainEvents();
        return office;
    }

    private static TenantSubscription Cancelled(int daysAgo)
    {
        var office = Active(Now.AddDays(-daysAgo - 20));
        office.CancelImmediately("Office asked to cancel", Guid.Empty, Now.AddDays(-daysAgo));
        office.ClearDomainEvents();
        return office;
    }

    private static TenantSubscription Active(DateTime start)
    {
        var plan = Plan("pro");
        return TenantSubscription
            .ActivateImmediately(
                Guid.NewGuid(),
                plan,
                plan.GetPublishedVersion()!,
                BillingCycle.Monthly,
                start,
                start.AddDays(30),
                Guid.Empty,
                start
            )
            .Value;
    }
}
