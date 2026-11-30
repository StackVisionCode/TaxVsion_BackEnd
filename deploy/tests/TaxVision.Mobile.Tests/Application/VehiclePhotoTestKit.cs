using BuildingBlocks.Results;
using BuildingBlocks.Tenancy;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using TaxVision.Mobile.Application.Vehicles;
using TaxVision.Mobile.Application.Vehicles.Commands;
using TaxVision.Mobile.Domain.Vehicles;
using TaxVision.Mobile.Infrastructure.Persistence;
using TaxVision.Mobile.Infrastructure.Persistence.Repositories;

namespace TaxVision.Mobile.Tests.Application;

/// <summary>Base en memoria y atajos de los handlers de vehículo para las pruebas de la foto.</summary>
internal static class VehiclePhotoTestKit
{
    public static readonly DateTime Now = new(2026, 11, 30, 12, 0, 0, DateTimeKind.Utc);

    public static MobileDbContext Database(string? name = null) =>
        new(
            new DbContextOptionsBuilder<MobileDbContext>()
                .UseInMemoryDatabase(name ?? Guid.NewGuid().ToString())
                .Options,
            new NoTenant()
        );

    public static Task<Result<VehicleResponse>> Create(
        MobileDbContext db,
        Guid tenant,
        Guid customer,
        VehicleInput input,
        IOptions<VehiclePhotoOptions>? options = null
    ) =>
        CreateVehicleHandler.Handle(
            new(tenant, customer, input),
            new VehicleRepository(db),
            db,
            options ?? TestVehicleOptions.Default,
            TimeProvider.System,
            default
        );

    public static Task<Result<VehicleResponse>> Update(
        MobileDbContext db,
        Guid tenant,
        Guid customer,
        Guid id,
        VehicleInput input,
        IOptions<VehiclePhotoOptions>? options = null
    ) =>
        UpdateVehicleHandler.Handle(
            new(tenant, customer, id, input),
            new VehicleRepository(db),
            db,
            options ?? TestVehicleOptions.Default,
            TimeProvider.System,
            default
        );

    /// <summary>Vehículo guardado con, opcionalmente, una foto vigente y una pendiente.</summary>
    public static async Task<Vehicle> SeedAsync(
        MobileDbContext db,
        Guid tenant,
        Guid customer,
        Guid? current = null,
        Guid? pending = null,
        string plate = "ABC-1"
    )
    {
        var vehicle = Vehicle
            .Create(tenant, customer, VehicleDetails.Create(plate, null, null, null, null, null, 0).Value, false, Now)
            .Value;
        if (current is { } currentId)
        {
            vehicle.BeginPhotoChange(currentId, Now);
            vehicle.ConfirmPhoto(currentId, Now);
        }
        if (pending is { } pendingId)
            vehicle.BeginPhotoChange(pendingId, Now);
        db.Vehicles.Add(vehicle);
        await db.SaveChangesAsync();
        db.ChangeTracker.Clear();
        return vehicle;
    }

    public static async Task<Vehicle> ReloadAsync(MobileDbContext db, Guid id)
    {
        db.ChangeTracker.Clear();
        return await db.Vehicles.IgnoreQueryFilters().SingleAsync(x => x.Id == id);
    }

    public static TimeProvider ClockAt(DateTime utc) => new FixedClock(utc);

    private sealed class FixedClock(DateTime utc) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => new(utc, TimeSpan.Zero);
    }

    private sealed class NoTenant : ITenantContext
    {
        public Guid TenantId => Guid.Empty;
        public bool HasTenant => false;

        public void SetTenant(Guid id) { }
    }
}
