using BuildingBlocks.Results;
using BuildingBlocks.Tenancy;
using Microsoft.EntityFrameworkCore;
using TaxVision.Mobile.Application.Platform.MileageRates;
using TaxVision.Mobile.Domain.Trips;
using TaxVision.Mobile.Domain.Vehicles;
using TaxVision.Mobile.Infrastructure.Persistence;
using TaxVision.Mobile.Infrastructure.Persistence.Repositories;
using TaxVision.Mobile.Tests.TestDoubles;

namespace TaxVision.Mobile.Tests.Integration;

/// <summary>Catálogo del IRS contra SQL real: siembra, versiones únicas y recálculo entre oficinas.</summary>
public sealed class StandardMileageRatesIntegrationTests
{
    private const string Url = IrsStandardMileageRates.SourceUrl;
    private static readonly MileageOperator Operator = new(OperatorStamps.OperatorId, OperatorStamps.Operator);

    [Fact]
    public async Task The_migration_leaves_every_seeded_rate_published_with_its_document()
    {
        await using var db = Db();

        var seeded = await db.StandardMileageRates.Where(r => r.Version == 1 && r.CreatedBy == null).ToListAsync();

        Assert.Equal(IrsStandardMileageRates.All.Count, seeded.Count);
        Assert.All(seeded, r => Assert.Equal((Url, "USD"), (r.SourceUrl, r.Currency)));
        Assert.Equal(
            "IRS Announcement 2026-11",
            seeded.Single(r => r.Purpose == "business" && r.EffectiveFrom == new DateOnly(2026, 7, 1)).Source
        );
    }

    [Fact]
    public async Task Two_operators_cannot_publish_or_correct_the_same_rate_at_once()
    {
        var period = new RatePeriod("charity", new DateOnly(2021, 6, 1), 0.15m, "USD");
        StandardMileageRate New() =>
            StandardMileageRate.Publish(period, "IRS test", Url, [], Operator.UserId, DateTime.UtcNow).Value;
        await using (var first = Db())
        {
            first.StandardMileageRates.Add(New());
            await first.SaveChangesAsync();
        }
        await using var second = Db();
        second.StandardMileageRates.Add(New());
        await Assert.ThrowsAsync<ConflictException>(() => second.SaveChangesAsync());

        await using var a = Db();
        await using var b = Db();
        var left = await Published(a, period);
        var right = await Published(b, period);
        a.Add(left.Correct(0.16m, "IRS test", Url, "Left", Operator.UserId, DateTime.UtcNow).Value);
        b.Add(right.Correct(0.17m, "IRS test", Url, "Right", Operator.UserId, DateTime.UtcNow).Value);
        await a.SaveChangesAsync();
        await Assert.ThrowsAsync<ConflictException>(() => b.SaveChangesAsync());
        await using var verify = Db();
        Assert.Equal(0.16m, (await Published(verify, period)).RatePerMile);
    }

    [Fact]
    public async Task A_correction_recalculates_the_closed_trips_of_every_office_once()
    {
        // Médica de 2023: ninguna otra prueba la usa.
        var from = new DateOnly(2023, 1, 1);
        var trips = new[] { await SeedTripAsync(Guid.NewGuid()), await SeedTripAsync(Guid.NewGuid()) };
        await using var db = Db();
        var rate = await Published(db, new("medical", from, 0.22m, "USD"));
        db.Add(rate.Correct(0.44m, "IRS test", Url, "Doubled", Operator.UserId, DateTime.UtcNow).Value);
        await db.SaveChangesAsync();
        db.ChangeTracker.Clear();

        var preview = (
            await PreviewDeductionRecalculationHandler.Handle(new("medical", 2023), Find(db), default)
        ).Value;
        var done = await RecalculateDeductionsHandler.Handle(
            new("medical", 2023, "Doubled", Operator),
            Find(db),
            new TripRepository(db),
            db,
            RecordingBus.Create().Bus,
            TimeProvider.System,
            default
        );

        Assert.Equal((2, 2), (preview.Trips, preview.Offices));
        Assert.Equal(new DeductionRecalculationResult(2, false), done.Value);
        await using var verify = Db();
        var stored = await verify.Trips.IgnoreQueryFilters().Where(t => trips.Contains(t.Id)).ToListAsync();
        Assert.All(stored, t => Assert.Equal(0.44m, t.DeductionRatePerMile));
        Assert.Equal(preview.AmountAfter, stored.Sum(t => t.DeductionAmount));
        Assert.Equal(
            2,
            await verify.TripDeductionChanges.IgnoreQueryFilters().CountAsync(c => trips.Contains(c.TripId))
        );
    }

    private static Task<StandardMileageRate> Published(MobileDbContext db, RatePeriod period) =>
        db.StandardMileageRates.SingleAsync(r =>
            r.Purpose == period.Purpose
            && r.EffectiveFrom == period.EffectiveFrom
            && r.Status == StandardMileageRateStatus.Published
        );

    private static TripDeductionRecalculation Find(MobileDbContext db) =>
        new(db, MileageRatesKit.Rates(db), new MileageRatesKit.Zones("UTC"));

    private static async Task<Guid> SeedTripAsync(Guid tenant)
    {
        await using var db = Db();
        var customer = Guid.NewGuid();
        var start = new DateTime(2023, 5, 2, 15, 0, 0, DateTimeKind.Utc);
        var vehicle = Vehicle
            .Create(tenant, customer, VehicleDetails.Create("TEST", null, null, null, null, null, 0).Value, true, start)
            .Value;
        db.Vehicles.Add(vehicle);
        await db.SaveChangesAsync();
        var trip = Trip.Start(
            tenant,
            customer,
            Guid.NewGuid(),
            vehicle.Id,
            "TEST",
            "medical",
            null,
            start,
            new(0, start, 40, -74, 5),
            start
        ).Value;
        Assert.True(
            trip.Complete(
                2,
                start.AddMinutes(9),
                [new(1, start.AddMinutes(9), 40.05, -74, 5)],
                start.AddMinutes(9)
            ).IsSuccess
        );
        trip.FixDeduction(await Published(db, new("medical", new DateOnly(2023, 1, 1), 0, "USD")), start.AddMinutes(9));
        db.Trips.Add(trip);
        await db.SaveChangesAsync();
        return trip.Id;
    }

    private static MobileDbContext Db() =>
        new(
            new DbContextOptionsBuilder<MobileDbContext>()
                .UseSqlServer(MobileIntegrationDatabase.ConnectionString)
                .Options,
            new NoTenant()
        );

    private sealed class NoTenant : ITenantContext
    {
        public Guid TenantId => Guid.Empty;
        public bool HasTenant => false;

        public void SetTenant(Guid id) { }
    }
}
