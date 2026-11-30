using TaxVision.Mobile.Domain.Vehicles;

namespace TaxVision.Mobile.Tests.Domain;

public sealed class VehiclePhotoTests
{
    private static readonly DateTime Now = new(2026, 11, 30, 12, 0, 0, DateTimeKind.Utc);

    [Fact]
    public void Begin_sets_the_pending_and_keeps_the_current()
    {
        var (vehicle, current) = WithCurrent();
        var next = Guid.NewGuid();

        vehicle.BeginPhotoChange(next, Now);

        Assert.Equal(current, vehicle.Photo.CurrentFileId);
        Assert.Equal(next, vehicle.Photo.PendingFileId);
        Assert.Equal(Now, vehicle.Photo.PendingRequestedAtUtc);
    }

    [Fact]
    public void Confirm_only_accepts_the_pending_file_and_returns_the_previous()
    {
        var (vehicle, current) = WithCurrent();
        var next = Guid.NewGuid();
        vehicle.BeginPhotoChange(next, Now);

        Assert.Equal(VehiclePhotoErrors.Stale, vehicle.ConfirmPhoto(Guid.NewGuid(), Now).Error);
        var confirmed = vehicle.ConfirmPhoto(next, Now);

        Assert.Equal(current, confirmed.Value);
        Assert.Equal(next, vehicle.Photo.CurrentFileId);
        Assert.Null(vehicle.Photo.PendingFileId);
    }

    [Fact]
    public void Discard_keeps_the_current_and_records_the_failure()
    {
        var (vehicle, current) = WithCurrent();
        var next = Guid.NewGuid();
        vehicle.BeginPhotoChange(next, Now);

        Assert.False(vehicle.DiscardPendingPhoto(Guid.NewGuid(), VehiclePhotoFailure.Infected));
        Assert.True(vehicle.DiscardPendingPhoto(next, VehiclePhotoFailure.Infected));

        Assert.Equal(current, vehicle.Photo.CurrentFileId);
        Assert.Null(vehicle.Photo.PendingFileId);
        Assert.Equal(VehiclePhotoFailure.Infected, vehicle.Photo.LastFailure);
    }

    [Fact]
    public void Pending_expires_after_ten_minutes_unless_under_review()
    {
        var vehicle = New();
        var pending = Guid.NewGuid();
        vehicle.BeginPhotoChange(pending, Now);

        Assert.False(vehicle.IsPendingPhotoExpired(Now.AddMinutes(9)));
        Assert.True(vehicle.IsPendingPhotoExpired(Now.AddMinutes(10)));
        Assert.True(vehicle.HoldPendingPhotoForReview(pending));
        Assert.False(vehicle.IsPendingPhotoExpired(Now.AddDays(3)));
        Assert.True(vehicle.Photo.IsPendingUnderReview);
    }

    [Fact]
    public void Remove_clears_current_and_pending_and_returns_both()
    {
        var (vehicle, current) = WithCurrent();
        var next = Guid.NewGuid();
        vehicle.BeginPhotoChange(next, Now);

        var files = vehicle.RemovePhoto(Now);

        Assert.Equal([current, next], files);
        Assert.Null(vehicle.Photo.CurrentFileId);
        Assert.Null(vehicle.Photo.PendingFileId);
        Assert.Empty(vehicle.RemovePhoto(Now));
    }

    [Fact]
    public void Releasing_a_deleted_file_drops_only_that_reference()
    {
        var (vehicle, current) = WithCurrent();
        var next = Guid.NewGuid();
        vehicle.BeginPhotoChange(next, Now);

        Assert.False(vehicle.ReleasePhotoFile(Guid.NewGuid(), Now));
        Assert.True(vehicle.ReleasePhotoFile(current, Now));

        Assert.Null(vehicle.Photo.CurrentFileId);
        Assert.Equal(next, vehicle.Photo.PendingFileId);
    }

    private static Vehicle New() =>
        Vehicle
            .Create(
                Guid.NewGuid(),
                Guid.NewGuid(),
                VehicleDetails.Create("ABC", null, null, null, null, null, 0).Value,
                false,
                Now
            )
            .Value;

    private static (Vehicle Vehicle, Guid Current) WithCurrent()
    {
        var vehicle = New();
        var current = Guid.NewGuid();
        vehicle.BeginPhotoChange(current, Now);
        vehicle.ConfirmPhoto(current, Now);
        return (vehicle, current);
    }
}
