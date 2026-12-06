using TaxVision.Subscription.Domain.AddOns;
using TaxVision.Subscription.Domain.Renewals;
using TaxVision.Subscription.Domain.ValueObjects;

namespace TaxVision.Subscription.Tests.Domain;

public sealed class TenantAddOnPauseTests
{
    private static readonly DateTime Purchased = new(2026, 12, 1, 0, 0, 0, DateTimeKind.Utc);

    [Fact]
    public void Pausing_stops_renewals_and_keeps_the_paid_period()
    {
        var addOn = Purchase();
        var paidUntil = addOn.CurrentPeriodEndUtc;

        var paused = addOn.Pause(Guid.Empty, Purchased.AddDays(10));

        Assert.True(paused.IsSuccess);
        Assert.Equal(AddOnStatus.Paused, addOn.Status);
        Assert.Equal(Purchased.AddDays(10), addOn.PausedAtUtc);
        Assert.Null(addOn.NextRenewalAtUtc);
        Assert.Equal(paidUntil, addOn.CurrentPeriodEndUtc);
        Assert.False(addOn.IsLive);
    }

    [Fact]
    public void Pausing_cancels_pending_charges_and_returns_their_keys()
    {
        var addOn = Purchase();
        addOn.BeginRenewal("renewal-key", addOn.CurrentPeriodEndUtc.AddMonths(1), Guid.Empty, Purchased.AddDays(29));

        var paused = addOn.Pause(Guid.Empty, Purchased.AddDays(29));

        Assert.Equal(["renewal-key"], paused.Value);
        Assert.All(addOn.Renewals, renewal => Assert.Equal(RenewalStatus.Cancelled, renewal.Status));
    }

    [Fact]
    public void A_past_due_add_on_can_be_paused()
    {
        var addOn = Purchase();
        addOn.MarkPastDueBecauseRenewalFailed("card_declined", Guid.Empty, Purchased.AddDays(31));

        var paused = addOn.Pause(Guid.Empty, Purchased.AddDays(32));

        Assert.True(paused.IsSuccess);
        Assert.Equal(AddOnStatus.Paused, addOn.Status);
    }

    [Fact]
    public void A_cancelled_add_on_cannot_be_paused()
    {
        var addOn = Purchase();
        addOn.CancelActive("no longer needed", Guid.Empty, Purchased.AddDays(2));

        var paused = addOn.Pause(Guid.Empty, Purchased.AddDays(3));

        Assert.True(paused.IsFailure);
        Assert.Equal("AddOn.InvalidTransition", paused.Error.Code);
    }

    [Fact]
    public void Resuming_moves_the_end_of_the_paid_period_by_the_length_of_the_pause()
    {
        var addOn = Purchase();
        var paidUntil = addOn.CurrentPeriodEndUtc;
        addOn.Pause(Guid.Empty, Purchased.AddDays(10));

        var resumed = addOn.Resume(Guid.Empty, Purchased.AddDays(100));

        Assert.True(resumed.IsSuccess);
        Assert.Equal(AddOnStatus.Active, addOn.Status);
        Assert.Null(addOn.PausedAtUtc);
        Assert.Equal(paidUntil.AddDays(90), addOn.CurrentPeriodEndUtc);
        Assert.Equal(addOn.CurrentPeriodEndUtc, addOn.NextRenewalAtUtc);
    }

    [Fact]
    public void Resuming_with_no_paid_time_left_renews_right_away()
    {
        var addOn = Purchase();
        var resumeAt = addOn.CurrentPeriodEndUtc.AddDays(40);
        addOn.MarkPastDueBecauseRenewalFailed("card_declined", Guid.Empty, addOn.CurrentPeriodEndUtc.AddDays(1));
        addOn.Pause(Guid.Empty, addOn.CurrentPeriodEndUtc.AddDays(2));

        addOn.Resume(Guid.Empty, resumeAt);

        Assert.Equal(resumeAt, addOn.CurrentPeriodEndUtc);
        Assert.Equal(resumeAt, addOn.NextRenewalAtUtc);
    }

    [Fact]
    public void Only_a_paused_add_on_can_be_resumed()
    {
        var addOn = Purchase();

        var resumed = addOn.Resume(Guid.Empty, Purchased.AddDays(1));

        Assert.True(resumed.IsFailure);
        Assert.Equal("AddOn.InvalidTransition", resumed.Error.Code);
    }

    [Fact]
    public void A_paused_add_on_can_be_cancelled()
    {
        var addOn = Purchase();
        addOn.Pause(Guid.Empty, Purchased.AddDays(1));

        var cancelled = addOn.CancelActive("Base subscription ended", Guid.Empty, Purchased.AddDays(2));

        Assert.True(cancelled.IsSuccess);
        Assert.Equal(AddOnStatus.Cancelled, addOn.Status);
    }

    [Fact]
    public void A_paused_add_on_is_not_renewed()
    {
        var addOn = Purchase();
        addOn.Pause(Guid.Empty, Purchased.AddDays(1));

        var renewal = addOn.BeginRenewal("key", addOn.CurrentPeriodEndUtc.AddMonths(1), Guid.Empty, Purchased);

        Assert.True(renewal.IsFailure);
    }

    [Fact]
    public void A_paused_add_on_still_counts_as_owned()
    {
        var addOn = Purchase();
        Assert.True(addOn.CountsAsOwned);

        addOn.Pause(Guid.Empty, Purchased.AddDays(1));
        Assert.True(addOn.CountsAsOwned);

        addOn.CancelActive("no longer needed", Guid.Empty, Purchased.AddDays(2));
        Assert.False(addOn.CountsAsOwned);
    }

    private static TenantAddOn Purchase()
    {
        var definition = AddOnDefinition
            .Create(
                AddOnCode.Create("addon.access.crm_mobile").Value,
                "CRM mobile app",
                "desc",
                "feature",
                allowMultipleInstances: false,
                [BillingCycle.Monthly],
                Guid.Empty,
                Purchased
            )
            .Value;

        return TenantAddOn
            .Purchase(
                Guid.NewGuid(),
                definition,
                quantity: 1,
                Money.Create(15m, "USD").Value,
                BillingCycle.Monthly,
                autoRenew: true,
                Guid.Empty,
                Purchased
            )
            .Value;
    }
}
