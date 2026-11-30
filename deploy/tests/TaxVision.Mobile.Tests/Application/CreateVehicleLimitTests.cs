using static TaxVision.Mobile.Tests.Application.VehiclePhotoTestKit;

namespace TaxVision.Mobile.Tests.Application;

public sealed class CreateVehicleLimitTests
{
    [Fact]
    public async Task Eleventh_vehicle_is_rejected_with_the_limit()
    {
        using var db = Database();
        var tenant = Guid.NewGuid();
        var customer = Guid.NewGuid();
        for (var i = 1; i <= 10; i++)
            Assert.True((await Create(db, tenant, customer, new($"CAR-{i}"))).IsSuccess);

        var eleventh = await Create(db, tenant, customer, new("CAR-11"));

        Assert.True(eleventh.IsFailure);
        Assert.Equal("Vehicle.LimitReached", eleventh.Error.Code);
        Assert.Equal(10, eleventh.Error.Params!["max"]);
    }

    [Fact]
    public async Task The_limit_counts_only_the_customers_own_vehicles()
    {
        using var db = Database();
        var tenant = Guid.NewGuid();
        for (var i = 1; i <= 10; i++)
            Assert.True((await Create(db, tenant, Guid.NewGuid(), new($"CAR-{i}"))).IsSuccess);

        Assert.True((await Create(db, tenant, Guid.NewGuid(), new("CAR-11"))).IsSuccess);
    }
}
