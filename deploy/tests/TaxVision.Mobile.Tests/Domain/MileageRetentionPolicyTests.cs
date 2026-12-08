using TaxVision.Mobile.Domain.Trips;

namespace TaxVision.Mobile.Tests.Domain;

/// <summary>Plazo del recorrido GPS: siete años por defecto y nunca menos que el mínimo de la plataforma.</summary>
public sealed class MileageRetentionPolicyTests
{
    private static readonly int Minimum = MileagePolicy.DaysFor(MileagePolicy.DefaultMinimumYears);

    [Fact]
    public void Default_period_and_minimum_are_seven_years()
    {
        Assert.Equal(2557, MileageRetentionPolicy.DefaultRetentionDays);
        Assert.Equal(2557, Minimum);
        Assert.Equal(MileageRetentionPolicy.MaxRetentionDays, MileagePolicy.DaysFor(MileagePolicy.HighestMinimumYears));
    }

    [Theory]
    [InlineData(null, 2557, 2557)]
    [InlineData(null, 1096, 2557)]
    [InlineData(null, 3653, 3653)]
    [InlineData(30, 2557, 2557)]
    [InlineData(3000, 2557, 3000)]
    public void The_period_never_goes_below_the_platform_minimum(int? configured, int minimum, int expected) =>
        Assert.Equal(expected, MileageRetentionPolicy.EffectiveDays(configured, minimum));

    private static readonly DateTime Now = new(2026, 11, 20, 12, 0, 0, DateTimeKind.Utc);

    [Theory]
    [InlineData(null)]
    [InlineData(2557)]
    [InlineData(3653)]
    public void A_valid_period_creates_the_policy_of_the_office(int? days)
    {
        var tenant = Guid.NewGuid();

        var created = MileageRetentionPolicy.Create(tenant, days, Minimum, Now);

        Assert.True(created.IsSuccess);
        Assert.Equal(tenant, created.Value.TenantId);
        Assert.Equal(days, created.Value.RetentionDays);
        Assert.Equal(Now, created.Value.UpdatedAtUtc);
    }

    // Regla de negocio: se devuelve el error, no se lanza.
    [Theory]
    [InlineData(0)]
    [InlineData(-1)]
    [InlineData(2556)]
    [InlineData(3654)]
    public void An_out_of_range_period_is_an_error_not_an_exception(int days)
    {
        var created = MileageRetentionPolicy.Create(Guid.NewGuid(), days, Minimum, Now);

        Assert.True(created.IsFailure);
        Assert.Equal(TripErrors.InvalidRetention, created.Error);
        Assert.Equal("Mobile.Retention.InvalidDays", created.Error.Code);
    }

    [Fact]
    public void A_policy_needs_an_office() =>
        Assert.True(MileageRetentionPolicy.Create(Guid.Empty, 3000, Minimum, Now).IsFailure);

    [Fact]
    public void An_invalid_update_is_rejected_and_keeps_the_previous_period()
    {
        var policy = MileageRetentionPolicy.Create(Guid.NewGuid(), 3000, Minimum, Now).Value;

        var updated = policy.Update(30, Minimum, Now.AddDays(1));

        Assert.Equal(TripErrors.InvalidRetention, updated.Error);
        Assert.Equal(3000, policy.RetentionDays);
        Assert.Equal(Now, policy.UpdatedAtUtc);
    }

    [Fact]
    public void A_valid_update_changes_the_period_and_can_clear_it()
    {
        var policy = MileageRetentionPolicy.Create(Guid.NewGuid(), 3000, Minimum, Now).Value;

        Assert.True(policy.Update(3200, Minimum, Now.AddDays(1)).IsSuccess);
        Assert.Equal(3200, policy.RetentionDays);
        Assert.True(policy.Update(null, Minimum, Now.AddDays(2)).IsSuccess);
        Assert.Null(policy.RetentionDays);
        Assert.Equal(Now.AddDays(2), policy.UpdatedAtUtc);
    }

    [Fact]
    public void The_platform_minimum_changes_between_three_and_ten_years_with_a_reason_and_history()
    {
        var policy = MileagePolicy.CreateDefault(Now);
        var actor = Guid.NewGuid();

        Assert.Equal(MileagePolicyErrors.InvalidYears, policy.ChangeMinimumRetention(2, "x", actor, Now).Error);
        Assert.Equal(MileagePolicyErrors.InvalidYears, policy.ChangeMinimumRetention(11, "x", actor, Now).Error);
        Assert.Equal(MileagePolicyErrors.InvalidReason, policy.ChangeMinimumRetention(8, " ", actor, Now).Error);
        Assert.Equal(MileagePolicyErrors.NoChange, policy.ChangeMinimumRetention(7, "x", actor, Now).Error);
        Assert.Empty(policy.Changes);

        Assert.True(policy.ChangeMinimumRetention(8, "Counsel advice", actor, Now).IsSuccess);

        var change = Assert.Single(policy.Changes);
        Assert.Equal(
            (7, 8, "Counsel advice", actor),
            (change.YearsBefore, change.YearsAfter, change.Reason, change.ChangedBy)
        );
    }
}
