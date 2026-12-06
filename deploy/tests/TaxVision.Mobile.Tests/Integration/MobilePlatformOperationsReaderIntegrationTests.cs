using BuildingBlocks.Tenancy;
using Microsoft.EntityFrameworkCore;
using TaxVision.Mobile.Application.Platform;
using TaxVision.Mobile.Domain.Trips;
using TaxVision.Mobile.Domain.Vehicles;
using TaxVision.Mobile.Infrastructure.Persistence;
using TaxVision.Mobile.Infrastructure.Platform;

namespace TaxVision.Mobile.Tests.Integration;

/// <summary>V2-F8-L12 contra SQL Server: accesos del personal y estado del barrido de fotos se traducen y cruzan oficinas.</summary>
public sealed class MobilePlatformOperationsReaderIntegrationTests
{
    private static readonly DateTime Now = new(2026, 12, 4, 12, 0, 0, DateTimeKind.Utc);

    [Fact]
    public async Task Reads_access_log_and_photo_sweep_status()
    {
        var tenant = Guid.NewGuid();
        var timedOut = Guid.NewGuid();
        await using (var db = Db())
        {
            db.StaffMileageAccessLogs.Add(
                StaffMileageAccessLog.Record(
                    tenant,
                    Guid.NewGuid(),
                    Guid.NewGuid(),
                    Guid.NewGuid(),
                    StaffMileageAccessLog.RouteViewed,
                    Now
                )
            );
            var pending = New(tenant, "SQL-OPS-1");
            pending.BeginPhotoChange(Guid.NewGuid(), Now);
            var failed = New(tenant, "SQL-OPS-2");
            failed.BeginPhotoChange(timedOut, Now);
            failed.DiscardPendingPhoto(timedOut, VehiclePhotoFailure.TimedOut);
            db.Vehicles.AddRange(pending, failed);
            await db.SaveChangesAsync();
        }

        await using (var db = Db())
        {
            var reader = new MobilePlatformOperationsReader(db, new FixedClock(Now.AddMinutes(11)));
            var access = await reader.ListStaffMileageAccessAsync(
                new ListStaffMileageAccessQuery(
                    tenant,
                    StaffMileageAccessLog.RouteViewed,
                    Now.AddDays(-1),
                    Now.AddDays(1)
                ),
                1,
                20,
                default
            );
            var sweep = await reader.GetVehiclePhotoSweepStatusAsync(default);

            Assert.Equal(1, access.TotalCount);
            Assert.True(sweep.Pending >= 1 && sweep.Overdue >= 1);
            Assert.Contains(sweep.LastFailures, f => f.Code == "timed_out" && f.Count >= 1);
        }
    }

    private static Vehicle New(Guid tenant, string plate) =>
        Vehicle
            .Create(
                tenant,
                Guid.NewGuid(),
                VehicleDetails.Create(plate, null, null, null, null, null, 0).Value,
                false,
                Now
            )
            .Value;

    private static MobileDbContext Db() =>
        new(
            new DbContextOptionsBuilder<MobileDbContext>()
                .UseSqlServer(MobileIntegrationDatabase.ConnectionString)
                .Options,
            new NoTenant()
        );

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
