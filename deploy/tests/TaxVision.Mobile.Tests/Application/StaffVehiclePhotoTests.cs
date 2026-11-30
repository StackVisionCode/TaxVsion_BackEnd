using TaxVision.Mobile.Application.Staff;
using TaxVision.Mobile.Domain.Trips;
using TaxVision.Mobile.Domain.Vehicles;
using TaxVision.Mobile.Infrastructure.Persistence.Repositories;
using static TaxVision.Mobile.Tests.Application.VehiclePhotoTestKit;

namespace TaxVision.Mobile.Tests.Application;

public sealed class StaffVehiclePhotoTests
{
    [Fact]
    public async Task Unassigned_staff_gets_not_found()
    {
        using var db = Database();
        var vehicle = await SeedAsync(db, Guid.NewGuid(), Guid.NewGuid(), current: Guid.NewGuid());
        var urls = new GetVehiclePhotoUrlHandlerTests.CountingUrls();

        var result = await StaffGetVehiclePhotoUrlHandler.Handle(
            new(new(vehicle.TenantId, Guid.NewGuid(), false, vehicle.CustomerId), vehicle.Id),
            new Assignments(assigned: false),
            new VehicleRepository(db),
            urls,
            default
        );

        Assert.Equal(TripErrors.NotFound, result.Error);
        Assert.Empty(urls.Signed);
    }

    [Fact]
    public async Task View_all_can_read_any_customers_vehicle_photo()
    {
        using var db = Database();
        var current = Guid.NewGuid();
        var vehicle = await SeedAsync(db, Guid.NewGuid(), Guid.NewGuid(), current: current);

        var result = await StaffGetVehiclePhotoUrlHandler.Handle(
            new(new(vehicle.TenantId, Guid.NewGuid(), true, vehicle.CustomerId), vehicle.Id),
            new Assignments(assigned: false),
            new VehicleRepository(db),
            new GetVehiclePhotoUrlHandlerTests.CountingUrls(),
            default
        );

        Assert.Equal(current, result.Value.FileId);
    }

    [Fact]
    public async Task Vehicle_of_another_customer_is_not_found()
    {
        using var db = Database();
        var tenant = Guid.NewGuid();
        var vehicle = await SeedAsync(db, tenant, Guid.NewGuid(), current: Guid.NewGuid());

        var result = await StaffGetVehiclePhotoUrlHandler.Handle(
            new(new(tenant, Guid.NewGuid(), false, Guid.NewGuid()), vehicle.Id),
            new Assignments(assigned: true),
            new VehicleRepository(db),
            new GetVehiclePhotoUrlHandlerTests.CountingUrls(),
            default
        );

        Assert.Equal(VehicleErrors.NotFound, result.Error);
    }

    private sealed class Assignments(bool assigned) : IStaffCustomerAssignments
    {
        public Task<bool> IsAssignedAsync(Guid tenantId, Guid userId, Guid customerId, CancellationToken ct) =>
            Task.FromResult(assigned);
    }
}
