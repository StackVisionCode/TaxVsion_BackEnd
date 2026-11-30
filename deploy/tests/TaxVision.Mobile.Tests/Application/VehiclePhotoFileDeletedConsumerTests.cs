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

public sealed class VehiclePhotoFileDeletedConsumerTests
{
    [Fact]
    public async Task Deleting_the_current_file_clears_the_reference()
    {
        using var db = Database();
        var current = Guid.NewGuid();
        var vehicle = await SeedAsync(db, Guid.NewGuid(), Guid.NewGuid(), current: current);

        await Deleted(db, vehicle.TenantId, current);

        Assert.Null((await ReloadAsync(db, vehicle.Id)).Photo.CurrentFileId);
    }

    [Fact]
    public async Task Unknown_file_is_ignored_without_writes()
    {
        using var db = Database();
        var current = Guid.NewGuid();
        var vehicle = await SeedAsync(db, Guid.NewGuid(), Guid.NewGuid(), current: current);

        await Deleted(db, vehicle.TenantId, Guid.NewGuid());
        await Deleted(db, Guid.NewGuid(), current);

        Assert.Equal(current, (await ReloadAsync(db, vehicle.Id)).Photo.CurrentFileId);
    }

    private static Task Deleted(
        TaxVision.Mobile.Infrastructure.Persistence.MobileDbContext db,
        Guid tenant,
        Guid fileId
    ) =>
        VehiclePhotoFileDeletedConsumer.Handle(
            new FileDeletedIntegrationEvent
            {
                TenantId = tenant,
                FileId = fileId,
                CreatedBy = Guid.NewGuid(),
            },
            new VehicleRepository(db),
            db,
            new CorrelationContext(),
            TimeProvider.System,
            default
        );
}
