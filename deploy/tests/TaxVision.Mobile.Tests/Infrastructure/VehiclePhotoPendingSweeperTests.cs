using Microsoft.EntityFrameworkCore;
using TaxVision.Mobile.Application.Vehicles;
using TaxVision.Mobile.Domain.Vehicles;
using TaxVision.Mobile.Infrastructure.Photos;
using static TaxVision.Mobile.Tests.Application.VehiclePhotoTestKit;

namespace TaxVision.Mobile.Tests.Infrastructure;

public sealed class VehiclePhotoPendingSweeperTests
{
    [Fact]
    public async Task Expired_pending_is_discarded_as_timed_out_and_the_current_is_kept()
    {
        using var db = Database();
        var (current, pending) = (Guid.NewGuid(), Guid.NewGuid());
        var vehicle = await SeedAsync(db, Guid.NewGuid(), Guid.NewGuid(), current: current, pending: pending);

        var discarded = await new VehiclePhotoPendingSweeper(db, ClockAt(Now.AddMinutes(11))).SweepOnceAsync(default);

        Assert.Equal(1, discarded);
        var reloaded = await ReloadAsync(db, vehicle.Id);
        Assert.Equal(current, reloaded.Photo.CurrentFileId);
        Assert.Null(reloaded.Photo.PendingFileId);
        Assert.Equal("timed_out", VehiclePhotoResponse.From(reloaded.Photo)!.FailureCode);
    }

    [Fact]
    public async Task Fresh_pending_is_not_swept()
    {
        using var db = Database();
        var vehicle = await SeedAsync(db, Guid.NewGuid(), Guid.NewGuid(), pending: Guid.NewGuid());

        Assert.Equal(0, await new VehiclePhotoPendingSweeper(db, ClockAt(Now.AddMinutes(5))).SweepOnceAsync(default));
        Assert.NotNull((await ReloadAsync(db, vehicle.Id)).Photo.PendingFileId);
    }

    [Fact]
    public async Task Pending_under_review_is_not_swept()
    {
        using var db = Database();
        var pending = Guid.NewGuid();
        var vehicle = await SeedAsync(db, Guid.NewGuid(), Guid.NewGuid(), pending: pending);
        var stored = await ReloadAsync(db, vehicle.Id);
        stored.HoldPendingPhotoForReview(pending);
        await db.SaveChangesAsync();

        Assert.Equal(0, await new VehiclePhotoPendingSweeper(db, ClockAt(Now.AddDays(2))).SweepOnceAsync(default));
        Assert.Equal(pending, (await ReloadAsync(db, vehicle.Id)).Photo.PendingFileId);
    }

    [Fact]
    public async Task Sweeps_in_batches()
    {
        using var db = Database();
        var tenant = Guid.NewGuid();
        for (var i = 0; i < VehiclePhotoPendingSweeper.BatchSize + 5; i++)
            await SeedAsync(db, tenant, Guid.NewGuid(), pending: Guid.NewGuid());
        var sweeper = new VehiclePhotoPendingSweeper(db, ClockAt(Now.AddMinutes(30)));

        Assert.Equal(VehiclePhotoPendingSweeper.BatchSize, await sweeper.SweepOnceAsync(default));
        db.ChangeTracker.Clear();
        Assert.Equal(5, await sweeper.SweepOnceAsync(default));
        Assert.DoesNotContain(db.Vehicles.IgnoreQueryFilters(), v => v.Photo.PendingFileId != null);
    }
}
