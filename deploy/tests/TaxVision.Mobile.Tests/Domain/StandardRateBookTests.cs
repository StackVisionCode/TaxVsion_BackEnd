using TaxVision.Mobile.Domain.Trips;
using TaxVision.Mobile.Tests.TestDoubles;

namespace TaxVision.Mobile.Tests.Domain;

/// <summary>Única regla de la deducción estimada: propósito y fecha local de la oficina.</summary>
public sealed class StandardRateBookTests
{
    private const double Mile = 1609.344;
    private static readonly StandardRateBook Book = MileageRatesKit.Book();

    private static TripDeductionFacts Trip(
        string purpose,
        DateTime startedUtc,
        TripStatus status = TripStatus.Completed,
        double miles = 10
    ) => new(purpose, status, startedUtc, miles * Mile, null, null, null);

    private static DateTime Utc(int year, int month, int day, int hour = 15) =>
        new(year, month, day, hour, 0, 0, DateTimeKind.Utc);

    [Theory]
    [InlineData("business", 2020, 6, 1, 0.575)]
    [InlineData("business", 2022, 6, 30, 0.585)]
    [InlineData("business", 2022, 7, 1, 0.625)]
    [InlineData("business", 2024, 6, 1, 0.67)]
    [InlineData("business", 2025, 12, 31, 0.70)]
    [InlineData("business", 2026, 6, 30, 0.725)]
    [InlineData("business", 2026, 7, 1, 0.76)]
    [InlineData("charity", 2026, 8, 1, 0.14)]
    [InlineData("medical", 2026, 2, 1, 0.205)]
    [InlineData("medical", 2026, 8, 1, 0.235)]
    [InlineData("moving", 2026, 8, 1, 0.235)]
    public void Each_date_uses_the_irs_rate_of_that_day(string purpose, int year, int month, int day, double rate) =>
        Assert.Equal((decimal)rate, Book.InForce(purpose, new DateOnly(year, month, day))?.RatePerMile);

    [Fact]
    public void A_rate_never_passes_december_31_of_its_year()
    {
        Assert.Null(Book.InForce("business", new DateOnly(2027, 1, 1)));
        Assert.Null(Book.InForce("business", new DateOnly(2019, 12, 31)));
        Assert.Equal(TripDeductionStatus.RateMissing, Book.Resolve(Trip("business", Utc(2027, 1, 2))).Status);
    }

    [Fact]
    public void A_rate_ends_the_day_before_the_next_one_or_on_december_31()
    {
        var first = Book.InForce("business", new DateOnly(2026, 1, 1))!;
        var second = Book.InForce("business", new DateOnly(2026, 7, 1))!;

        Assert.Equal(new DateOnly(2026, 6, 30), Book.EffectiveTo(first));
        Assert.Equal(new DateOnly(2026, 12, 31), Book.EffectiveTo(second));
    }

    [Fact]
    public void The_office_local_date_decides_the_rate()
    {
        var newYork = MileageRatesKit.Book(TimeZoneInfo.FindSystemTimeZoneById("America/New_York"));

        // 1 de julio a las 02:00 UTC es todavía 30 de junio en Nueva York.
        var trip = Trip("business", Utc(2026, 7, 1, 2));

        Assert.Equal(0.725m, newYork.Resolve(trip).RatePerMile);
        Assert.Equal(0.76m, Book.Resolve(trip).RatePerMile);
        Assert.Equal(new DateOnly(2025, 12, 31), newYork.LocalDate(Utc(2026, 1, 1, 3)));
    }

    [Fact]
    public void The_amount_rounds_to_cents()
    {
        Assert.Equal(7.25m, Book.Resolve(Trip("business", Utc(2026, 3, 1))).Amount);
        Assert.Equal(0.73m, Book.Resolve(Trip("business", Utc(2026, 3, 1), miles: 1)).Amount);
    }

    [Fact]
    public void Every_trip_without_an_amount_says_why()
    {
        Assert.Equal(TripDeductionStatus.NotDeductible, Book.Resolve(Trip("personal", Utc(2026, 3, 1))).Status);
        Assert.Equal(
            TripDeductionStatus.Pending,
            Book.Resolve(Trip("business", Utc(2026, 3, 1), TripStatus.InProgress)).Status
        );
        Assert.Equal(
            TripDeductionStatus.Cancelled,
            Book.Resolve(Trip("business", Utc(2026, 3, 1), TripStatus.Cancelled)).Status
        );
    }

    [Fact]
    public void What_was_fixed_on_the_trip_wins_over_the_current_catalog()
    {
        var rate = Book.InForce("business", new DateOnly(2026, 3, 1))!;
        var trip = Trip("business", Utc(2026, 3, 1)) with { RateId = rate.Id, RatePerMile = 0.70m, Amount = 7m };

        var deduction = Book.Resolve(trip);

        Assert.Equal((0.70m, 7m, false), (deduction.RatePerMile, deduction.Amount, deduction.CalculatedLater));
        Assert.True(Book.Resolve(Trip("business", Utc(2026, 3, 1))).CalculatedLater);
    }

    [Fact]
    public void Moving_uses_the_medical_rate_and_personal_has_none()
    {
        foreach (var medical in IrsStandardMileageRates.All.Where(p => p.Purpose == "medical"))
            Assert.Contains(medical with { Purpose = "moving" }, IrsStandardMileageRates.All);
        Assert.DoesNotContain(IrsStandardMileageRates.All, p => p.Purpose == "personal");
        Assert.All(IrsStandardMileageRates.All, p => Assert.Equal("USD", p.Currency));
    }

    [Fact]
    public void The_reimbursement_uses_the_saved_office_rate_then_the_one_of_that_date_and_never_the_irs_rate()
    {
        RatePeriod[] office =
        [
            new("business", new DateOnly(2026, 1, 1), 0.50m, "USD"),
            new("business", new DateOnly(2026, 4, 1), 0.90m, "USD"),
        ];
        var trip = Trip("business", Utc(2026, 3, 31));
        OfficeReimbursement? For(decimal? saved, DateOnly date, IReadOnlyList<RatePeriod> rates) =>
            OfficeReimbursement.For(trip, saved, saved is null ? null : "USD", date, rates);

        Assert.Equal(6.10m, For(0.61m, new(2026, 3, 31), office)?.Amount);
        Assert.Equal(5.00m, For(null, new(2026, 3, 31), office)?.Amount);
        Assert.Equal(9.00m, For(null, new(2026, 4, 1), office)?.Amount);
        Assert.Null(For(null, new(2026, 4, 1), []));
        Assert.Null(OfficeReimbursement.For(trip with { Purpose = "personal" }, 0.61m, "USD", new(2026, 4, 1), office));
    }
}
