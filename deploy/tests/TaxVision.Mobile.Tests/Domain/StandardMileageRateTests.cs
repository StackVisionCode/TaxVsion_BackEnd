using BuildingBlocks.Results;
using TaxVision.Mobile.Domain.Trips;

namespace TaxVision.Mobile.Tests.Domain;

/// <summary>Versiones del catálogo del IRS: publicar, corregir y retirar sin borrar historial.</summary>
public sealed class StandardMileageRateTests
{
    private const string Url = "https://www.irs.gov/pub/irs-drop/n-27-01.pdf";
    private static readonly Guid Operator = Guid.NewGuid();
    private static readonly DateTime Now = new(2026, 12, 7, 12, 0, 0, DateTimeKind.Utc);

    private static Result<StandardMileageRate> Publish(
        string purpose = "business",
        decimal rate = 0.78m,
        string? source = "IRS Notice 2027-01",
        string? url = Url,
        int year = 2027,
        params StandardMileageRate[] previous
    ) =>
        StandardMileageRate.Publish(
            new(purpose, new DateOnly(year, 1, 1), rate, "USD"),
            source,
            url,
            previous,
            Operator,
            Now
        );

    [Fact]
    public void A_new_rate_starts_published_as_version_one()
    {
        var rate = Publish().Value;

        Assert.Equal((1, StandardMileageRateStatus.Published), (rate.Version, rate.Status));
        Assert.Equal((Operator, Now), (rate.CreatedBy!.Value, rate.CreatedAtUtc));
    }

    [Theory]
    [InlineData("http://www.irs.gov/rates")]
    [InlineData("https://irs.gov.example.com/rates")]
    [InlineData("https://notirs.gov/rates")]
    [InlineData("https://irs.gov@example.com/rates")]
    [InlineData("not a link")]
    [InlineData(null)]
    public void Only_https_links_of_irs_gov_are_accepted(string? url) =>
        Assert.Equal(StandardMileageRateErrors.InvalidUrl, Publish(url: url).Error);

    [Theory]
    [InlineData(0)]
    [InlineData(-0.5)]
    [InlineData(10.01)]
    [InlineData(0.72555)]
    public void A_rate_outside_the_limits_is_rejected(double rate) =>
        Assert.Equal(StandardMileageRateErrors.InvalidRate, Publish(rate: (decimal)rate).Error);

    [Fact]
    public void Personal_far_dates_and_a_missing_document_are_rejected()
    {
        Assert.Equal(StandardMileageRateErrors.InvalidPurpose, Publish("personal").Error);
        Assert.Equal(StandardMileageRateErrors.InvalidDate, Publish(year: 2028).Error);
        Assert.Equal(StandardMileageRateErrors.InvalidDocument, Publish(source: " ").Error);
    }

    [Fact]
    public void A_second_rate_for_the_same_date_must_be_a_correction() =>
        Assert.Equal(StandardMileageRateErrors.AlreadyPublished, Publish(previous: Publish().Value).Error);

    [Fact]
    public void A_correction_closes_the_version_and_creates_the_next_one()
    {
        var first = Publish().Value;

        var second = first.Correct(0.79m, "IRS Notice 2027-01", Url, " Typo ", Operator, Now.AddDays(1)).Value;

        Assert.Equal((StandardMileageRateStatus.Superseded, 0.78m), (first.Status, first.RatePerMile));
        Assert.Equal(("Typo", Now.AddDays(1)), (first.ClosedReason, first.ClosedAtUtc!.Value));
        Assert.Equal((2, 0.79m, "Typo"), (second.Version, second.RatePerMile, second.Reason));
        Assert.Equal(first.EffectiveFrom, second.EffectiveFrom);
        Assert.Equal(
            StandardMileageRateErrors.NotPublished,
            first.Correct(0.80m, "IRS Notice 2027-01", Url, "Again", Operator, Now).Error
        );
    }

    [Fact]
    public void A_rejected_correction_changes_nothing()
    {
        var rate = Publish().Value;

        Assert.Equal(
            StandardMileageRateErrors.InvalidReason,
            rate.Correct(0.79m, "IRS Notice 2027-01", Url, " ", Operator, Now).Error
        );
        Assert.Equal(
            StandardMileageRateErrors.NoChange,
            rate.Correct(0.78m, "IRS Notice 2027-01", Url, "Same", Operator, Now).Error
        );
        Assert.Equal(StandardMileageRateStatus.Published, rate.Status);
    }

    [Fact]
    public void A_withdrawn_rate_stays_as_history_and_the_date_can_be_published_again()
    {
        var rate = Publish().Value;
        Assert.Equal(StandardMileageRateErrors.InvalidReason, rate.Withdraw(null, Operator, Now).Error);

        Assert.True(rate.Withdraw("Wrong year", Operator, Now).IsSuccess);

        Assert.Equal(StandardMileageRateStatus.Withdrawn, rate.Status);
        Assert.Equal(StandardMileageRateErrors.NotPublished, rate.Withdraw("Again", Operator, Now).Error);
        Assert.Equal(2, Publish(previous: rate).Value.Version);
    }
}
