using BuildingBlocks.Messaging.CloudStorageIntegrationEvents;
using BuildingBlocks.Messaging.CustomerIntegrationEvents;
using BuildingBlocks.Results;
using BuildingBlocks.Web.Common;
using TaxVision.Mobile.Application.Vehicles.Abstractions;
using TaxVision.Mobile.Application.Vehicles.Commands;
using TaxVision.Mobile.Application.Vehicles.Photos;
using TaxVision.Mobile.Application.Vehicles.Queries;
using TaxVision.Mobile.Domain.Trips;
using TaxVision.Mobile.Domain.Vehicles;
using TaxVision.Mobile.Infrastructure.Persistence.Repositories;
using static TaxVision.Mobile.Tests.Application.VehiclePhotoTestKit;

namespace TaxVision.Mobile.Tests.Application;

public sealed class DeleteVehiclePhotoCleanupTests
{
    [Fact]
    public async Task Deleting_a_vehicle_requests_deletion_of_its_current_and_pending_photos()
    {
        using var db = Database();
        var (current, pending) = (Guid.NewGuid(), Guid.NewGuid());
        var vehicle = await SeedAsync(db, Guid.NewGuid(), Guid.NewGuid(), current: current, pending: pending);
        var (bus, recorder) = RecordingBus.Create();

        var result = await Delete(db, bus, vehicle);

        Assert.True(result.IsSuccess);
        var deletion = Assert.IsType<FilesDeletionRequestedIntegrationEvent>(Assert.Single(recorder.Published));
        Assert.Equal(VehiclePhotoMessages.Reasons.VehicleDeleted, deletion.Reason);
        Assert.Equal(vehicle.Id, deletion.SourceReferenceId);
        Assert.Equal([current, pending], deletion.Files.Select(f => f.FileId));
    }

    [Fact]
    public async Task A_vehicle_with_trips_is_not_deleted_and_nothing_is_published()
    {
        using var db = Database();
        var vehicle = await SeedAsync(db, Guid.NewGuid(), Guid.NewGuid(), current: Guid.NewGuid());
        var at = DateTime.UtcNow.AddMinutes(-5);
        var trip = Trip.Start(
            vehicle.TenantId,
            vehicle.CustomerId,
            Guid.NewGuid(),
            vehicle.Id,
            "ABC-1",
            "business",
            null,
            at,
            new GpsSample(0, at, 40, -74, 5),
            DateTime.UtcNow
        );
        db.Trips.Add(trip.Value);
        await db.SaveChangesAsync();
        var (bus, recorder) = RecordingBus.Create();

        var result = await Delete(db, bus, vehicle);

        Assert.Equal(TripErrors.VehicleInUse, result.Error);
        Assert.Empty(recorder.Published);
    }

    private static Task<Result> Delete(
        TaxVision.Mobile.Infrastructure.Persistence.MobileDbContext db,
        Wolverine.IMessageBus bus,
        Vehicle vehicle
    ) =>
        DeleteVehicleHandler.Handle(
            new(vehicle.TenantId, vehicle.CustomerId, vehicle.Id),
            new VehicleRepository(db),
            db,
            new TripRepository(db),
            bus,
            new CorrelationContext(),
            default
        );
}
