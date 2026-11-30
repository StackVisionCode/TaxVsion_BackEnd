using BuildingBlocks.Tenancy;
using Microsoft.EntityFrameworkCore;
using TaxVision.Mobile.Application.Vehicles;
using TaxVision.Mobile.Domain.Vehicles;
using TaxVision.Mobile.Infrastructure.Persistence;
using TaxVision.Mobile.Infrastructure.Persistence.Repositories;
using TaxVision.Mobile.Infrastructure.Photos;

namespace TaxVision.Mobile.Tests.Integration;

/// <summary>Columnas e índices de la foto contra SQL Server: búsqueda por archivo, barrido y lectura del estado.</summary>
public sealed class VehiclePhotoSqlIntegrationTests
{
    private static readonly DateTime Now = new(2026, 11, 30, 12, 0, 0, DateTimeKind.Utc);

    [Fact]
    public async Task Photo_reference_round_trips_and_is_found_by_file()
    {
        var (tenant, customer) = (Guid.NewGuid(), Guid.NewGuid());
        var (current, pending) = (Guid.NewGuid(), Guid.NewGuid());
        Guid id;
        await using (var db = Db())
        {
            var vehicle = New(tenant, customer, "SQL-PH-1");
            vehicle.BeginPhotoChange(current, Now);
            vehicle.ConfirmPhoto(current, Now);
            vehicle.BeginPhotoChange(pending, Now);
            db.Vehicles.Add(vehicle);
            await db.SaveChangesAsync();
            id = vehicle.Id;
        }

        await using (var db = Db())
        {
            var repo = new VehicleRepository(db);
            Assert.Equal(id, (await repo.FindByPhotoFileAsync(tenant, customer, pending, default))!.Id);
            Assert.Equal(id, (await repo.FindByPhotoFileAsync(tenant, current, default))!.Id);
            Assert.Null(await repo.FindByPhotoFileAsync(Guid.NewGuid(), current, default));
            Assert.Single(await repo.ListWithPhotosAsync(tenant, customer, default));
            Assert.Equal(1, await repo.CountAsync(tenant, customer, default));
            var response = VehicleResponse.From((await repo.FindAsync(tenant, customer, id, default))!);
            Assert.Equal(current, response.VehiclePhoto!.FileId);
            Assert.Equal("processing", response.VehiclePhoto.Status);
        }
    }

    [Fact]
    public async Task Sweeper_discards_an_expired_pending_on_sql_server()
    {
        var pending = Guid.NewGuid();
        Guid id;
        await using (var db = Db())
        {
            var vehicle = New(Guid.NewGuid(), Guid.NewGuid(), "SQL-PH-2");
            vehicle.BeginPhotoChange(pending, Now.AddYears(-1));
            db.Vehicles.Add(vehicle);
            await db.SaveChangesAsync();
            id = vehicle.Id;
        }

        await using (var db = Db())
            await new VehiclePhotoPendingSweeper(db, TimeProvider.System).SweepOnceAsync(default);

        await using (var db = Db())
        {
            var reloaded = await db.Vehicles.IgnoreQueryFilters().SingleAsync(x => x.Id == id);
            Assert.Null(reloaded.Photo.PendingFileId);
            Assert.Equal(VehiclePhotoFailure.TimedOut, reloaded.Photo.LastFailure);
        }
    }

    private static Vehicle New(Guid tenant, Guid customer, string plate) =>
        Vehicle
            .Create(tenant, customer, VehicleDetails.Create(plate, null, null, null, null, null, 0).Value, false, Now)
            .Value;

    private static MobileDbContext Db() =>
        new(
            new DbContextOptionsBuilder<MobileDbContext>()
                .UseSqlServer(MobileIntegrationDatabase.ConnectionString)
                .Options,
            new NoTenant()
        );

    private sealed class NoTenant : ITenantContext
    {
        public Guid TenantId => Guid.Empty;
        public bool HasTenant => false;

        public void SetTenant(Guid id) { }
    }
}
