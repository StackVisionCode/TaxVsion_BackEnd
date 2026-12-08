using Microsoft.EntityFrameworkCore;
using TaxVision.Mobile.Application.Trips;
using TaxVision.Mobile.Application.Trips.Commands;
using TaxVision.Mobile.Application.Trips.Queries;
using TaxVision.Mobile.Application.Vehicles;
using TaxVision.Mobile.Application.Vehicles.Commands;
using TaxVision.Mobile.Domain.Trips;
using TaxVision.Mobile.Infrastructure.Persistence;
using TaxVision.Mobile.Infrastructure.Persistence.Repositories;
using TaxVision.Mobile.Tests.TestDoubles;

namespace TaxVision.Mobile.Tests.Infrastructure;

public sealed class TripHandlerTests
{
    [Fact]
    public async Task Replays_do_not_duplicate_points_or_create_trips_and_payload_mismatch_is_conflict()
    {
        using var db = Db();
        var repo = new TripRepository(db);
        var rates = MileageRatesKit.Rates(db);
        var vehicles = new VehicleRepository(db);
        var t = Guid.NewGuid();
        var c = Guid.NewGuid();
        var vehicle = (
            await CreateVehicleHandler.Handle(
                new(t, c, new("ABC")),
                vehicles,
                db,
                TestVehicleOptions.Default,
                TimeProvider.System,
                default
            )
        ).Value;
        var at = DateTimeOffset.UtcNow.AddMinutes(-10);
        var request = new StartTripInput(Guid.NewGuid(), vehicle.Id, "business", at, new(0, at, 40, -74, 5));
        var first = await StartTripHandler.Handle(
            new(t, c, request),
            repo,
            vehicles,
            rates,
            db,
            TimeProvider.System,
            default
        );
        var again = await StartTripHandler.Handle(
            new(t, c, request),
            repo,
            vehicles,
            rates,
            db,
            TimeProvider.System,
            default
        );
        Assert.Equal(first.Value.Id, again.Value.Id);
        Assert.True(again.Value.Replayed);
        Assert.Single(await db.Trips.IgnoreQueryFilters().ToListAsync());
        Assert.Equal(
            TripErrors.Replay,
            (
                await StartTripHandler.Handle(
                    new(t, c, request with { Purpose = "personal" }),
                    repo,
                    vehicles,
                    rates,
                    db,
                    TimeProvider.System,
                    default
                )
            ).Error
        );
        var command = new ChangeTripCommand(
            t,
            c,
            first.Value.Id,
            TripAction.Tracking,
            2,
            at.AddMinutes(1),
            [new(1, at.AddMinutes(1), 40.01, -74, 5)]
        );
        Assert.True((await ChangeTripHandler.Handle(command, repo, rates, db, TimeProvider.System, default)).IsSuccess);
        Assert.True(
            (await ChangeTripHandler.Handle(command, repo, rates, db, TimeProvider.System, default)).Value.Replayed
        );
        Assert.Equal(2, await db.TripPoints.IgnoreQueryFilters().CountAsync());
        Assert.Equal(
            TripErrors.Replay,
            (
                await ChangeTripHandler.Handle(
                    command with
                    {
                        ObservedAt = at.AddMinutes(2),
                    },
                    repo,
                    rates,
                    db,
                    TimeProvider.System,
                    default
                )
            ).Error
        );
        Assert.Equal(
            TripErrors.NotFound,
            (await GetTripHandler.Handle(new(t, Guid.NewGuid(), first.Value.Id), repo, rates, default)).Error
        );
        Assert.Equal(
            TripErrors.NotFound,
            (
                await ChangeTripHandler.Handle(
                    command with
                    {
                        TenantId = Guid.NewGuid(),
                    },
                    repo,
                    rates,
                    db,
                    TimeProvider.System,
                    default
                )
            ).Error
        );
        Assert.Empty(await db.Trips.ToListAsync());
        Assert.Equal(
            TripErrors.VehicleInUse,
            (
                await DeleteVehicleHandler.Handle(
                    new(t, c, vehicle.Id),
                    vehicles,
                    db,
                    repo,
                    RecordingBus.Create().Bus,
                    new BuildingBlocks.Web.Common.CorrelationContext(),
                    default
                )
            ).Error
        );
        Assert.True(
            (
                await ChangeTripHandler.Handle(
                    new(t, c, first.Value.Id, TripAction.Complete, 3, at.AddMinutes(2)),
                    repo,
                    rates,
                    db,
                    TimeProvider.System,
                    default
                )
            ).IsSuccess
        );
        var delete = new ChangeTripCommand(t, c, first.Value.Id, TripAction.Delete, 4, at.AddMinutes(3));
        Assert.True((await ChangeTripHandler.Handle(delete, repo, rates, db, TimeProvider.System, default)).IsSuccess);
        Assert.True(
            (await ChangeTripHandler.Handle(delete, repo, rates, db, TimeProvider.System, default)).Value.Replayed
        );
        Assert.Equal(
            TripErrors.NotFound,
            (await GetTripHandler.Handle(new(t, c, first.Value.Id), repo, rates, default)).Error
        );
        Assert.Empty((await ListTripsHandler.Handle(new(t, c, new()), repo, rates, default)).Value.Items);
    }

    [Fact]
    public async Task Creation_cannot_use_another_customers_vehicle_and_the_configuration_says_if_a_rate_is_missing()
    {
        using var db = Db();
        var repo = new TripRepository(db);
        var rates = MileageRatesKit.Rates(db);
        var vehicles = new VehicleRepository(db);
        var t = Guid.NewGuid();
        var c = Guid.NewGuid();
        var vehicle = (
            await CreateVehicleHandler.Handle(
                new(t, c, new("ABC")),
                vehicles,
                db,
                TestVehicleOptions.Default,
                TimeProvider.System,
                default
            )
        ).Value;
        var at = DateTimeOffset.UtcNow;
        var input = new StartTripInput(Guid.NewGuid(), vehicle.Id, "business", at, new(0, at, 40, -74, 5));
        Assert.Equal(
            TripErrors.NotFound,
            (
                await StartTripHandler.Handle(
                    new(t, Guid.NewGuid(), input),
                    repo,
                    vehicles,
                    rates,
                    db,
                    TimeProvider.System,
                    default
                )
            ).Error
        );
        async Task<MileageConfigurationResponse> Config(string purpose, DateOnly date) =>
            (
                await MileageConfigurationHandler.Handle(new(t, purpose, date), rates, TimeProvider.System, default)
            ).Value;
        var august = await Config("business", new DateOnly(2026, 8, 3));
        Assert.Equal((0.76m, true), (august.MileageRate, august.IsConfigured));
        Assert.Equal(new DateOnly(2026, 12, 31), august.EffectiveTo);
        var old = await Config("business", new DateOnly(2019, 8, 3));
        Assert.Equal((null, false, true), (old.MileageRate, old.IsConfigured, old.IsDeductible));
        Assert.False((await Config("personal", new DateOnly(2026, 8, 3))).IsDeductible);
    }

    [Theory]
    [InlineData(0, 20)]
    [InlineData(1, 101)]
    public async Task Invalid_pagination_is_rejected(int page, int size)
    {
        using var db = Db();
        var result = await ListTripsHandler.Handle(
            new(Guid.NewGuid(), Guid.NewGuid(), new(page, size)),
            new TripRepository(db),
            MileageRatesKit.Rates(db),
            default
        );
        Assert.True(result.IsFailure);
    }

    private static MobileDbContext Db() => MileageRatesKit.Db();
}
