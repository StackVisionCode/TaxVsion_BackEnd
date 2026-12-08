using BuildingBlocks.Results;
using Microsoft.EntityFrameworkCore;
using TaxVision.Mobile.Application.Platform.MileageRates;
using TaxVision.Mobile.Application.Trips;
using TaxVision.Mobile.Application.Trips.Commands;
using TaxVision.Mobile.Application.Trips.Queries;
using TaxVision.Mobile.Application.Vehicles.Commands;
using TaxVision.Mobile.Domain.Trips;
using TaxVision.Mobile.Infrastructure.Persistence;
using TaxVision.Mobile.Infrastructure.Persistence.Repositories;
using TaxVision.Mobile.Tests.TestDoubles;

namespace TaxVision.Mobile.Tests.Infrastructure;

/// <summary>La deducción de un viaje: se fija al cerrarlo, cambia con el propósito y solo se recalcula a propósito.</summary>
public sealed class TripDeductionHandlerTests : IDisposable
{
    private const string Url = "https://www.irs.gov/tax-professionals/standard-mileage-rates";
    private static readonly DateTimeOffset August = new(2026, 8, 3, 15, 0, 0, TimeSpan.Zero);
    private static readonly DateOnly NextYear = new(2027, 1, 1);
    private static readonly FixedClock December = new(new DateTime(2026, 12, 7, 12, 0, 0, DateTimeKind.Utc));
    private static readonly MileageOperator Operator = new(OperatorStamps.OperatorId, OperatorStamps.Operator);

    private readonly MobileDbContext _db = MileageRatesKit.Db();
    private readonly (Wolverine.IMessageBus Bus, RecordingBus Recorder) _bus = RecordingBus.Create();
    private readonly Guid _tenant = Guid.NewGuid();
    private readonly Guid _customer = Guid.NewGuid();

    public void Dispose() => _db.Dispose();

    [Fact]
    public async Task A_completed_business_trip_gets_the_irs_rate_without_any_office_rate()
    {
        var trip = await CompletedTripAsync(August);

        Assert.Equal((0.76m, "USD"), (trip.RatePerMile, trip.Currency));
        Assert.Equal(("Calculated", false), (trip.Deduction.Status, trip.Deduction.CalculatedLater));
        Assert.Equal("IRS Announcement 2026-11", trip.Deduction.Source);
        Assert.Equal(trip.EstimatedAmount, trip.Deduction.Amount);
        var stored = await StoredAsync(trip.Id);
        Assert.Equal(0.76m, stored.DeductionRatePerMile);
        Assert.NotNull(stored.DeductionCalculatedAtUtc);
    }

    [Fact]
    public async Task The_office_reimbursement_never_changes_the_deduction()
    {
        var today = DateOnly.FromDateTime(August.UtcDateTime);
        _db.MileageRates.Add(
            MileageRate
                .Create(_tenant, "business", today, 0.90m, "USD", Guid.NewGuid(), today, August.UtcDateTime)
                .Value
        );
        await _db.SaveChangesAsync();

        var trip = await CompletedTripAsync(August);

        Assert.Equal(0.76m, trip.RatePerMile);
        Assert.Equal(0.90m, (await StoredAsync(trip.Id)).RatePerMile);
    }

    [Fact]
    public async Task The_office_time_zone_decides_the_rate_of_a_trip_near_midnight()
    {
        // 1 de julio a las 02:00 UTC es todavía 30 de junio en Nueva York.
        var trip = await CompletedTripAsync(new(2026, 7, 1, 2, 0, 0, TimeSpan.Zero), "America/New_York");

        Assert.Equal(0.725m, trip.RatePerMile);
    }

    [Fact]
    public async Task A_completed_personal_trip_is_worth_zero_and_says_it_is_not_deductible()
    {
        var trip = await CompletedTripAsync(August, purpose: "personal");

        Assert.Equal((0m, "NotDeductible"), (trip.EstimatedAmount, trip.Deduction.Status));
        Assert.Null(trip.Deduction.Amount);
        Assert.Equal(0, (await StatisticsAsync()).TripsWithoutRate);
    }

    [Fact]
    public async Task Changing_the_purpose_recalculates_the_trip_and_leaves_before_and_after()
    {
        var trip = await CompletedTripAsync(August);

        var edited = await ChangeAsync(
            new(_tenant, _customer, trip.Id, TripAction.Edit, 3, August.AddMinutes(20), Purpose: "medical")
        );

        Assert.Equal(0.235m, edited.RatePerMile);
        var change = Assert.Single(await _db.TripDeductionChanges.IgnoreQueryFilters().ToListAsync());
        Assert.Equal(
            (TripDeductionChange.PurposeChanged, "business", "medical"),
            (change.Cause, change.PurposeBefore, change.PurposeAfter)
        );
        Assert.Equal((0.76m, 0.235m), (change.RateBefore, change.RateAfter));
        Assert.Equal((trip.EstimatedAmount, edited.EstimatedAmount), (change.AmountBefore, change.AmountAfter));
    }

    [Fact]
    public async Task Editing_only_the_notes_changes_no_amount()
    {
        var trip = await CompletedTripAsync(August);

        var edited = await ChangeAsync(
            new(
                _tenant,
                _customer,
                trip.Id,
                TripAction.Edit,
                3,
                August.AddMinutes(20),
                Purpose: "business",
                Notes: "Visit"
            )
        );

        Assert.Equal(trip.EstimatedAmount, edited.EstimatedAmount);
        Assert.Empty(await _db.TripDeductionChanges.IgnoreQueryFilters().ToListAsync());
    }

    // Viajes de antes de fijar la tasa: se muestran con la de su fecha sin reescribirlos.
    [Fact]
    public async Task An_old_trip_without_a_fixed_rate_is_shown_with_the_rate_of_its_date()
    {
        var trip = await CompletedTripAsync(August);
        (await TrackedAsync(trip.Id)).FixDeduction(null, August.UtcDateTime);
        await _db.SaveChangesAsync();

        var read = (
            await GetTripHandler.Handle(
                new(_tenant, _customer, trip.Id),
                new TripRepository(_db),
                MileageRatesKit.Rates(_db),
                default
            )
        ).Value;

        Assert.Equal((trip.EstimatedAmount, true), (read.EstimatedAmount, read.Deduction.CalculatedLater));
        Assert.Null((await StoredAsync(trip.Id)).DeductionRateId);
        var statistics = await StatisticsAsync();
        Assert.Equal(0, statistics.TripsWithoutRate);
        Assert.Equal(trip.EstimatedAmount, Assert.Single(statistics.EstimatedAmounts).Amount);
    }

    [Fact]
    public async Task Correcting_a_rate_changes_closed_trips_only_after_the_recalculation_is_confirmed()
    {
        var trip = await CompletedTripAsync(August);
        var rate = await _db.StandardMileageRates.AsNoTracking().SingleAsync(r => r.Id == trip.MileageRateId);

        var corrected = Assert.Single((await CorrectAsync([rate.Id], 0.80m, "IRS fixed the notice")).Value);

        Assert.Equal((2, "Published"), (corrected.Version, corrected.Status));
        Assert.Equal(trip.EstimatedAmount, (await StoredAsync(trip.Id)).DeductionAmount);
        var preview = await PreviewAsync();
        Assert.Equal((1, 1, trip.EstimatedAmount), (preview.Trips, preview.Offices, preview.AmountBefore));
        Assert.True(preview.AmountAfter > preview.AmountBefore);

        var result = await RecalculateAsync("IRS fixed the notice");

        Assert.Equal(new DeductionRecalculationResult(1, false), result);
        var stored = await StoredAsync(trip.Id);
        Assert.Equal((0.80m, preview.AmountAfter), (stored.DeductionRatePerMile, stored.DeductionAmount));
        var change = Assert.Single(await _db.TripDeductionChanges.IgnoreQueryFilters().ToListAsync());
        Assert.Equal(
            (TripDeductionChange.RateRecalculated, OperatorStamps.OperatorId),
            (change.Cause, change.ChangedBy!.Value)
        );
        Assert.Equal(0, (await PreviewAsync()).Trips);
        Assert.Equal(new DeductionRecalculationResult(0, false), await RecalculateAsync("Again"));
    }

    [Fact]
    public async Task A_recalculation_needs_a_reason_and_a_deductible_purpose()
    {
        var rejected = await RecalculateDeductionsHandler.Handle(
            new("business", 2026, " ", Operator),
            Recalculation(),
            new TripRepository(_db),
            _db,
            _bus.Bus,
            TimeProvider.System,
            default
        );
        var personal = await PreviewDeductionRecalculationHandler.Handle(
            new("personal", 2026),
            Recalculation(),
            default
        );

        Assert.Equal(StandardMileageRateErrors.InvalidReason, rejected.Error);
        Assert.Equal(StandardMileageRateErrors.InvalidPurpose, personal.Error);
    }

    [Fact]
    public async Task Publishing_and_withdrawing_a_period_are_audited_after_saving()
    {
        var savedBeforePublish = false;
        _bus.Recorder.OnPublish = _ =>
            savedBeforePublish = _db.StandardMileageRates.Any(r => r.EffectiveFrom == NextYear);

        var published = await PublishAsync(("business", 0.78m), ("charity", 0.14m));
        var audit = OperatorStamps.SingleAudit(_bus.Recorder.Published);
        var withdrawn = await WithdrawAsync([.. published.Value.Select(r => r.Id)], "Wrong date");

        Assert.True(savedBeforePublish);
        Assert.Contains("0.78", audit.AfterJson);
        Assert.All(published.Value, r => Assert.Equal(new DateOnly(2027, 12, 31), r.EffectiveTo));
        Assert.Equal(2, withdrawn.Value.Count);
        Assert.All(withdrawn.Value, r => Assert.Equal(("Withdrawn", "Wrong date"), (r.Status, r.ClosedReason)));
        var book = await MileageRatesKit.Rates(_db).BookAsync(_tenant, default);
        Assert.Null(book.InForce("business", new DateOnly(2027, 2, 1)));
    }

    [Fact]
    public async Task A_period_is_published_whole_or_not_at_all()
    {
        Assert.True((await PublishAsync(("business", 0.78m))).IsSuccess);

        var again = await PublishAsync(("medical", 0.24m), ("business", 0.79m));
        var repeated = await PublishAsync(("medical", 0.24m), ("medical", 0.25m));
        var empty = await PublishAsync();
        var invalid = await PublishAsync(("medical", 0.24m), ("charity", 0m));

        Assert.Equal(StandardMileageRateErrors.AlreadyPublished, again.Error);
        Assert.Equal(StandardMileageRateErrors.InvalidSelection, repeated.Error);
        Assert.Equal(StandardMileageRateErrors.InvalidSelection, empty.Error);
        Assert.Equal(StandardMileageRateErrors.InvalidRate, invalid.Error);
        await _db.SaveChangesAsync();
        Assert.Equal(
            "business",
            (await _db.StandardMileageRates.SingleAsync(r => r.EffectiveFrom == NextYear)).Purpose
        );
    }

    [Fact]
    public async Task Medical_and_moving_are_corrected_together()
    {
        var period = (await PublishAsync(("medical", 0.24m), ("moving", 0.24m))).Value;

        var corrected = await CorrectAsync([.. period.Select(r => r.Id)], 0.25m, "IRS fixed the notice");

        Assert.Equal(["medical", "moving"], corrected.Value.Select(r => r.Purpose));
        Assert.All(corrected.Value, r => Assert.Equal((0.25m, 2), (r.RatePerMile, r.Version)));
        var stale = await CorrectAsync([.. period.Select(r => r.Id)], 0.26m, "Again");
        Assert.Equal(StandardMileageRateErrors.NotPublished, stale.Error);
    }

    [Fact]
    public async Task A_correction_only_takes_existing_rates_of_one_period()
    {
        var next = Assert.Single((await PublishAsync(("medical", 0.24m))).Value);
        var seeded = await _db.StandardMileageRates.FirstAsync(r => r.EffectiveFrom != NextYear);

        var mixed = await CorrectAsync([next.Id, seeded.Id], 0.25m, "Mixed");
        var missing = await CorrectAsync([next.Id, Guid.NewGuid()], 0.25m, "Missing");
        var none = await WithdrawAsync([], "None");

        Assert.Equal(StandardMileageRateErrors.InvalidSelection, mixed.Error);
        Assert.Equal(StandardMileageRateErrors.NotFound, missing.Error);
        Assert.Equal(StandardMileageRateErrors.InvalidSelection, none.Error);
        await _db.SaveChangesAsync();
        Assert.All(await _db.StandardMileageRates.ToListAsync(), r => Assert.Equal(1, r.Version));
    }

    [Fact]
    public async Task Changing_the_minimum_retention_is_saved_audited_and_applied_to_offices()
    {
        var policies = new MileagePolicyRepository(_db);
        Assert.Equal(2557, await policies.MinimumDaysAsync(default));

        var changed = await ChangeMileagePolicyHandler.Handle(
            new(8, "Counsel advice", Operator),
            policies,
            _db,
            _bus.Bus,
            TimeProvider.System,
            default
        );

        Assert.Equal(8, changed.Value.MinimumRetentionYears);
        Assert.Equal("Counsel advice", Assert.Single(changed.Value.Changes).Reason);
        Assert.Equal("Counsel advice", OperatorStamps.SingleAudit(_bus.Recorder.Published).Reason);
        var office = await MileageRetentionHandler.Handle(new(_tenant), new TripRepository(_db), policies, default);
        Assert.Equal((2922, 2922), (office.Value.EffectiveRetentionDays, office.Value.MinimumRetentionDays));
    }

    [Fact]
    public async Task The_office_sees_the_irs_rates_of_the_year_and_which_one_is_in_force()
    {
        var clock = new FixedClock(new DateTime(2026, 12, 7, 12, 0, 0, DateTimeKind.Utc));

        var rates = (
            await ListStandardRatesHandler.Handle(new(_tenant, null), MileageRatesKit.Rates(_db), clock, default)
        ).Value;

        Assert.Equal((2026, 8), (rates.Year, rates.Rates.Count));
        Assert.Equal(0.76m, Assert.Single(rates.Rates, r => r is { Purpose: "business", InForce: true }).RatePerMile);
        Assert.Contains(2020, rates.Years);
    }

    private async Task<TripResponse> CompletedTripAsync(
        DateTimeOffset at,
        string iana = "UTC",
        string purpose = "business"
    )
    {
        var trips = new TripRepository(_db);
        var vehicles = new VehicleRepository(_db);
        var vehicle = (
            await CreateVehicleHandler.Handle(
                new(_tenant, _customer, new("ABC")),
                vehicles,
                _db,
                TestVehicleOptions.Default,
                TimeProvider.System,
                default
            )
        ).Value;
        var started = await StartTripHandler.Handle(
            new(_tenant, _customer, new(Guid.NewGuid(), vehicle.Id, purpose, at, new(0, at, 40, -74, 5))),
            trips,
            vehicles,
            MileageRatesKit.Rates(_db, iana),
            _db,
            TimeProvider.System,
            default
        );
        return await ChangeAsync(
            new(
                _tenant,
                _customer,
                started.Value.Id,
                TripAction.Complete,
                2,
                at.AddMinutes(9),
                [new(1, at.AddMinutes(9), 40.01, -74, 5)]
            ),
            iana
        );
    }

    private async Task<TripResponse> ChangeAsync(ChangeTripCommand command, string iana = "UTC")
    {
        var changed = await ChangeTripHandler.Handle(
            command,
            new TripRepository(_db),
            MileageRatesKit.Rates(_db, iana),
            _db,
            TimeProvider.System,
            default
        );
        Assert.True(changed.IsSuccess, changed.IsFailure ? changed.Error.Code : null);
        return changed.Value;
    }

    private async Task<TripStatisticsResponse> StatisticsAsync() =>
        (
            await TripStatisticsHandler.Handle(
                new(_tenant, _customer, "UTC"),
                new TripRepository(_db),
                MileageRatesKit.Rates(_db),
                TimeProvider.System,
                default
            )
        ).Value;

    private Task<Result<IReadOnlyList<StandardRateItem>>> PublishAsync(params (string Purpose, decimal Rate)[] rates) =>
        PublishStandardRatesHandler.Handle(
            new(
                NextYear,
                "IRS Notice 2027-01",
                Url,
                rates.Select(r => new StandardRateInput(r.Purpose, r.Rate)).ToArray(),
                Operator
            ),
            MileageRatesKit.Rates(_db),
            _db,
            _bus.Bus,
            December,
            default
        );

    private Task<Result<IReadOnlyList<StandardRateItem>>> CorrectAsync(Guid[] ids, decimal rate, string reason) =>
        CorrectStandardRatesHandler.Handle(
            new(ids, rate, "IRS Announcement 2026-11", Url, reason, Operator),
            MileageRatesKit.Rates(_db),
            _db,
            _bus.Bus,
            December,
            default
        );

    private Task<Result<IReadOnlyList<StandardRateItem>>> WithdrawAsync(Guid[] ids, string reason) =>
        WithdrawStandardRatesHandler.Handle(
            new(ids, reason, Operator),
            MileageRatesKit.Rates(_db),
            _db,
            _bus.Bus,
            December,
            default
        );

    private async Task<DeductionRecalculationPreview> PreviewAsync() =>
        (await PreviewDeductionRecalculationHandler.Handle(new("business", 2026), Recalculation(), default)).Value;

    private async Task<DeductionRecalculationResult> RecalculateAsync(string reason) =>
        (
            await RecalculateDeductionsHandler.Handle(
                new("business", 2026, reason, Operator),
                Recalculation(),
                new TripRepository(_db),
                _db,
                _bus.Bus,
                TimeProvider.System,
                default
            )
        ).Value;

    private TripDeductionRecalculation Recalculation() =>
        new(_db, MileageRatesKit.Rates(_db), new MileageRatesKit.Zones("UTC"));

    private Task<Trip> StoredAsync(Guid id) =>
        _db.Trips.IgnoreQueryFilters().AsNoTracking().SingleAsync(t => t.Id == id);

    private Task<Trip> TrackedAsync(Guid id) => _db.Trips.IgnoreQueryFilters().SingleAsync(t => t.Id == id);

    private sealed class FixedClock(DateTime utcNow) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => new(utcNow);
    }
}
