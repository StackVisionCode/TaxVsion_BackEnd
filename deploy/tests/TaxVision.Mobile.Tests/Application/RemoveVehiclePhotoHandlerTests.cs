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

public sealed class RemoveVehiclePhotoHandlerTests
{
    [Fact]
    public async Task Requests_deletion_with_expected_owner_and_folder()
    {
        using var db = Database();
        var (current, pending) = (Guid.NewGuid(), Guid.NewGuid());
        var vehicle = await SeedAsync(db, Guid.NewGuid(), Guid.NewGuid(), current: current, pending: pending);
        var (bus, recorder) = RecordingBus.Create();

        var result = await RemoveVehiclePhotoHandler.Handle(
            new(vehicle.TenantId, vehicle.CustomerId, vehicle.Id),
            new VehicleRepository(db),
            db,
            bus,
            new CorrelationContext(),
            TimeProvider.System,
            default
        );

        Assert.True(result.IsSuccess);
        var deletion = Assert.IsType<FilesDeletionRequestedIntegrationEvent>(Assert.Single(recorder.Published));
        Assert.Equal(VehiclePhotoMessages.Reasons.Removed, deletion.Reason);
        Assert.Equal([current, pending], deletion.Files.Select(f => f.FileId));
        Assert.All(
            deletion.Files,
            f =>
            {
                Assert.Equal("Customer", f.ExpectedOwnerType);
                Assert.Equal(vehicle.CustomerId, f.ExpectedOwnerId);
                Assert.Equal("VehiclePhotos", f.ExpectedFolderType);
            }
        );
        Assert.Null((await ReloadAsync(db, vehicle.Id)).Photo.CurrentFileId);
    }

    [Fact]
    public async Task Without_photo_is_a_no_op()
    {
        using var db = Database();
        var vehicle = await SeedAsync(db, Guid.NewGuid(), Guid.NewGuid());
        var (bus, recorder) = RecordingBus.Create();

        var result = await RemoveVehiclePhotoHandler.Handle(
            new(vehicle.TenantId, vehicle.CustomerId, vehicle.Id),
            new VehicleRepository(db),
            db,
            bus,
            new CorrelationContext(),
            TimeProvider.System,
            default
        );

        Assert.True(result.IsSuccess);
        Assert.Empty(recorder.Published);
    }
}
