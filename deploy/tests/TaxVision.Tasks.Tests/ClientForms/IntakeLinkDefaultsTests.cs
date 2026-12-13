using TaxVision.Tasks.ClientForms.Domain.Participants;

namespace TaxVision.Tasks.Tests.ClientForms;

// D-54 (SP-34): un enlace público de captación nunca nace sin vencimiento ni tope.
public sealed class IntakeLinkDefaultsTests
{
    private static readonly DateTime Now = new(2026, 12, 10, 12, 0, 0, DateTimeKind.Utc);

    [Fact]
    public void The_initial_defaults_are_ninety_days_and_five_hundred_submissions()
    {
        var defaults = IntakeLinkDefaults.Initial();

        Assert.Equal(90, defaults.LifetimeDays);
        Assert.Equal(500, defaults.MaxSubmissions);
    }

    [Fact]
    public void A_link_without_limits_gets_the_defaults()
    {
        var (expiresAtUtc, maxSubmissions) = IntakeLinkDefaults.Initial().Apply(null, null, Now);

        Assert.Equal(Now.AddDays(90), expiresAtUtc);
        Assert.Equal(500, maxSubmissions);
    }

    [Fact]
    public void Limits_chosen_by_the_office_are_kept()
    {
        var chosen = Now.AddDays(10);

        var (expiresAtUtc, maxSubmissions) = IntakeLinkDefaults.Initial().Apply(chosen, 20, Now);

        Assert.Equal(chosen, expiresAtUtc);
        Assert.Equal(20, maxSubmissions);
    }

    [Theory]
    [InlineData(0, 500)]
    [InlineData(366, 500)]
    [InlineData(90, 0)]
    [InlineData(90, 100_001)]
    public void Out_of_range_defaults_are_rejected(int days, int max)
    {
        var defaults = IntakeLinkDefaults.Initial();

        var result = defaults.Change(days, max, Guid.NewGuid(), Now);

        Assert.True(result.IsFailure);
        Assert.Equal(90, defaults.LifetimeDays);
    }

    [Fact]
    public void An_operator_can_change_the_defaults()
    {
        var defaults = IntakeLinkDefaults.Initial();
        var operatorId = Guid.NewGuid();

        var result = defaults.Change(30, 100, operatorId, Now);

        Assert.True(result.IsSuccess);
        Assert.Equal(30, defaults.LifetimeDays);
        Assert.Equal(100, defaults.MaxSubmissions);
        Assert.Equal(operatorId, defaults.UpdatedByUserId);
    }
}
