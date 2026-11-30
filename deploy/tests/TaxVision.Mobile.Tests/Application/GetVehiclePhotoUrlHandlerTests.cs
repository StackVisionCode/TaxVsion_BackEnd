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

public sealed class GetVehiclePhotoUrlHandlerTests
{
    [Fact]
    public async Task Never_signs_a_legacy_storage_reference()
    {
        using var db = Database();
        var tenant = Guid.NewGuid();
        var customer = Guid.NewGuid();
        var created = await Create(
            db,
            tenant,
            customer,
            new("ABC", Photo: "storage:12345678-1234-1234-1234-123456789abc")
        );
        var urls = new CountingUrls();

        var result = await GetVehiclePhotoUrlHandler.Handle(
            new(tenant, customer, created.Value.Id),
            new VehicleRepository(db),
            urls,
            default
        );

        Assert.Equal(VehiclePhotoErrors.NotFound, result.Error);
        Assert.Empty(urls.Signed);
    }

    [Fact]
    public async Task Signs_only_the_current_file()
    {
        using var db = Database();
        var (current, pending) = (Guid.NewGuid(), Guid.NewGuid());
        var vehicle = await SeedAsync(db, Guid.NewGuid(), Guid.NewGuid(), current: current, pending: pending);
        var urls = new CountingUrls();

        var result = await GetVehiclePhotoUrlHandler.Handle(
            new(vehicle.TenantId, vehicle.CustomerId, vehicle.Id),
            new VehicleRepository(db),
            urls,
            default
        );

        Assert.Equal(current, result.Value.FileId);
        Assert.Equal([current], urls.Signed);
    }

    [Fact]
    public async Task Listing_vehicles_never_calls_cloud_storage()
    {
        using var db = Database();
        var vehicle = await SeedAsync(db, Guid.NewGuid(), Guid.NewGuid(), current: Guid.NewGuid());

        var page = await ListVehiclesHandler.Handle(
            new(vehicle.TenantId, vehicle.CustomerId),
            new VehicleRepository(db),
            default
        );

        Assert.Equal("ready", Assert.Single(page.Value.Items).VehiclePhoto!.Status);
    }

    internal sealed class CountingUrls : IVehiclePhotoUrlClient
    {
        public List<Guid> Signed { get; } = [];

        public Task<Result<VehiclePhotoUrlResponse>> GetUrlAsync(Guid tenantId, Guid fileId, CancellationToken ct)
        {
            Signed.Add(fileId);
            return Task.FromResult(
                Result.Success(new VehiclePhotoUrlResponse(fileId, new Uri("https://files.test/x"), DateTime.UtcNow))
            );
        }
    }
}
