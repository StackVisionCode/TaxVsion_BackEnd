using static TaxVision.Mobile.Tests.Application.VehiclePhotoTestKit;

namespace TaxVision.Mobile.Tests.Application;

public sealed class UpdateVehiclePhotoRulesTests
{
    private const string Stored = "storage:12345678-1234-1234-1234-123456789abc";
    private const string Other = "storage:87654321-4321-4321-4321-cba987654321";

    [Fact]
    public async Task Omitted_photo_does_not_clear_the_stored_value()
    {
        using var db = Database();
        var (tenant, customer, id) = await Seed(db, Stored);

        var updated = await Update(db, tenant, customer, id, new("ABC", Model: "Civic"));

        Assert.True(updated.IsSuccess);
        Assert.Equal(Stored, updated.Value.Photo);
    }

    [Fact]
    public async Task New_external_url_is_rejected()
    {
        using var db = Database();
        var (tenant, customer, id) = await Seed(db, Stored);

        var updated = await Update(db, tenant, customer, id, new("ABC", Photo: "https://evil.example/car.jpg"));

        Assert.True(updated.IsFailure);
        Assert.Equal("Vehicle.Photo.ExternalUrlNotAllowed", updated.Error.Code);
    }

    [Fact]
    public async Task Resending_the_stored_value_is_a_no_op()
    {
        using var db = Database();
        var (tenant, customer, id) = await Seed(db, Stored);

        var updated = await Update(db, tenant, customer, id, new("ABC", Photo: Stored));

        Assert.Equal(Stored, updated.Value.Photo);
    }

    [Fact]
    public async Task New_storage_reference_is_accepted_while_the_legacy_switch_is_on()
    {
        using var db = Database();
        var (tenant, customer, id) = await Seed(db, Stored);

        var updated = await Update(db, tenant, customer, id, new("ABC", Photo: Other));

        Assert.Equal(Other, updated.Value.Photo);
    }

    [Fact]
    public async Task New_storage_reference_is_ignored_when_the_legacy_switch_is_off()
    {
        using var db = Database();
        var (tenant, customer, id) = await Seed(db, Stored);

        var updated = await Update(
            db,
            tenant,
            customer,
            id,
            new("ABC", Photo: Other),
            TestVehicleOptions.With(acceptLegacyReference: false)
        );

        Assert.True(updated.IsSuccess);
        Assert.Equal(Stored, updated.Value.Photo);
    }

    [Fact]
    public async Task Editing_details_does_not_touch_the_new_photo()
    {
        using var db = Database();
        var current = Guid.NewGuid();
        var vehicle = await SeedAsync(db, Guid.NewGuid(), Guid.NewGuid(), current: current);

        var updated = await Update(db, vehicle.TenantId, vehicle.CustomerId, vehicle.Id, new("NEW-PLATE"));

        Assert.Equal(current, updated.Value.VehiclePhoto!.FileId);
        Assert.Equal("ready", updated.Value.VehiclePhoto.Status);
    }

    private static async Task<(Guid Tenant, Guid Customer, Guid Id)> Seed(
        TaxVision.Mobile.Infrastructure.Persistence.MobileDbContext db,
        string photo
    )
    {
        var tenant = Guid.NewGuid();
        var customer = Guid.NewGuid();
        var created = await Create(db, tenant, customer, new("ABC", Photo: photo));
        return (tenant, customer, created.Value.Id);
    }
}
