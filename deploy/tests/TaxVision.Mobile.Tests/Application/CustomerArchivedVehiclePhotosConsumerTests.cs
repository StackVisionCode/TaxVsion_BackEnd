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

public sealed class CustomerArchivedVehiclePhotosConsumerTests
{
    [Fact]
    public async Task Archiving_clears_every_vehicle_photo_in_one_deletion_message()
    {
        using var db = Database();
        var (tenant, customer) = (Guid.NewGuid(), Guid.NewGuid());
        var (a, b, c) = (Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid());
        var first = await SeedAsync(db, tenant, customer, current: a, pending: b, plate: "A-1");
        var second = await SeedAsync(db, tenant, customer, current: c, plate: "B-2");
        await SeedAsync(db, tenant, Guid.NewGuid(), current: Guid.NewGuid(), plate: "OTHER");
        var (bus, recorder) = RecordingBus.Create();

        await Archive(db, bus, tenant, customer);

        var deletion = Assert.IsType<FilesDeletionRequestedIntegrationEvent>(Assert.Single(recorder.Published));
        Assert.Equal(VehiclePhotoMessages.Reasons.CustomerArchived, deletion.Reason);
        Assert.Equal(new[] { a, b, c }.Order(), deletion.Files.Select(f => f.FileId).Order());
        Assert.Null((await ReloadAsync(db, first.Id)).Photo.CurrentFileId);
        Assert.Null((await ReloadAsync(db, second.Id)).Photo.CurrentFileId);
    }

    [Fact]
    public async Task Redelivery_is_a_no_op()
    {
        using var db = Database();
        var (tenant, customer) = (Guid.NewGuid(), Guid.NewGuid());
        await SeedAsync(db, tenant, customer, current: Guid.NewGuid());
        var (bus, recorder) = RecordingBus.Create();

        await Archive(db, bus, tenant, customer);
        await Archive(db, bus, tenant, customer);

        Assert.Single(recorder.Published);
    }

    [Fact]
    public async Task Vehicles_are_kept()
    {
        using var db = Database();
        var (tenant, customer) = (Guid.NewGuid(), Guid.NewGuid());
        var vehicle = await SeedAsync(db, tenant, customer, current: Guid.NewGuid());
        var (bus, _) = RecordingBus.Create();

        await Archive(db, bus, tenant, customer);

        Assert.Equal("ABC-1", (await ReloadAsync(db, vehicle.Id)).Details.Plate);
    }

    private static Task Archive(
        TaxVision.Mobile.Infrastructure.Persistence.MobileDbContext db,
        Wolverine.IMessageBus bus,
        Guid tenant,
        Guid customer
    ) =>
        CustomerArchivedVehiclePhotosConsumer.Handle(
            new CustomerArchivedIntegrationEvent
            {
                TenantId = tenant,
                CustomerId = customer,
                ArchivedByUserId = Guid.NewGuid(),
            },
            new VehicleRepository(db),
            db,
            bus,
            new CorrelationContext(),
            TimeProvider.System,
            default
        );
}
