using System.Reflection;
using BuildingBlocks.Authorization;
using BuildingBlocks.Web.ActorTypeAuthorization;
using TaxVision.Mobile.Api.Controllers;
using TaxVision.Mobile.Application.Platform;
using TaxVision.Mobile.Domain.Trips;
using TaxVision.Mobile.Domain.Vehicles;
using TaxVision.Mobile.Infrastructure.Platform;
using static TaxVision.Mobile.Tests.Application.VehiclePhotoTestKit;

namespace TaxVision.Mobile.Tests.Application;

/// <summary>V2-F8-L12: accesos del personal al GPS y barrido de fotos, solo metadatos para plataforma.</summary>
public sealed class StaffMileageAccessAdminTests
{
    [Fact]
    public async Task Has_no_coordinates()
    {
        using var db = Database();
        var tenant = Guid.NewGuid();
        var staff = Guid.NewGuid();
        var trip = Guid.NewGuid();
        db.StaffMileageAccessLogs.Add(
            StaffMileageAccessLog.Record(tenant, staff, Guid.NewGuid(), trip, StaffMileageAccessLog.RouteViewed, Now)
        );
        db.StaffMileageAccessLogs.Add(
            StaffMileageAccessLog.Record(
                Guid.NewGuid(),
                Guid.NewGuid(),
                Guid.NewGuid(),
                null,
                StaffMileageAccessLog.TripsExported,
                Now.AddMinutes(-5)
            )
        );
        await db.SaveChangesAsync();

        var result = await ListStaffMileageAccessHandler.Handle(
            new ListStaffMileageAccessQuery(tenant, null, null, null, 1, 20),
            new MobilePlatformOperationsReader(db, ClockAt(Now)),
            default
        );

        var row = Assert.Single(result.Value.Items);
        Assert.Equal(
            (tenant, staff, trip, StaffMileageAccessLog.RouteViewed),
            (row.TenantId, row.StaffUserId, row.TripId, row.Action)
        );
        // Sin coordenadas, sin cliente, sin nombres: solo quién, qué viaje, qué acción y cuándo.
        string[] forbidden = ["lat", "lng", "lon", "coordinate", "point", "address", "customer", "name"];
        Assert.All(
            typeof(StaffMileageAccessAdminItem).GetProperties(),
            p => Assert.DoesNotContain(forbidden, f => p.Name.Contains(f, StringComparison.OrdinalIgnoreCase))
        );
    }

    [Fact]
    public async Task Caps_page_size_and_returns_total()
    {
        using var db = Database();
        var tenant = Guid.NewGuid();
        for (var i = 0; i < 130; i++)
            db.StaffMileageAccessLogs.Add(
                StaffMileageAccessLog.Record(
                    tenant,
                    Guid.NewGuid(),
                    Guid.NewGuid(),
                    null,
                    StaffMileageAccessLog.TripsExported,
                    Now.AddMinutes(-i)
                )
            );
        await db.SaveChangesAsync();

        var result = await ListStaffMileageAccessHandler.Handle(
            new ListStaffMileageAccessQuery(null, null, null, null, 1, 500),
            new MobilePlatformOperationsReader(db, ClockAt(Now)),
            default
        );

        Assert.Equal(100, result.Value.Items.Count);
        Assert.Equal(130, result.Value.TotalCount);
        // Las más recientes primero.
        Assert.Equal(Now, result.Value.Items[0].OccurredAtUtc);
    }

    [Fact]
    public async Task Photo_sweep_status_counts_pending_overdue_and_failures()
    {
        using var db = Database();
        var tenant = Guid.NewGuid();
        await SeedAsync(db, tenant, Guid.NewGuid(), pending: Guid.NewGuid());
        var review = Guid.NewGuid();
        var held = await SeedAsync(db, tenant, Guid.NewGuid(), pending: review);
        var timedOut = Guid.NewGuid();
        var failed = await SeedAsync(db, tenant, Guid.NewGuid(), pending: timedOut);
        (await ReloadAsync(db, held.Id)).HoldPendingPhotoForReview(review);
        await db.SaveChangesAsync();
        (await ReloadAsync(db, failed.Id)).DiscardPendingPhoto(timedOut, VehiclePhotoFailure.TimedOut);
        await db.SaveChangesAsync();

        // Once minutos después: la pendiente fresca ya venció y espera el barrido.
        var status = await GetVehiclePhotoSweepStatusHandler.Handle(
            new GetVehiclePhotoSweepStatusQuery(),
            new MobilePlatformOperationsReader(db, ClockAt(Now.AddMinutes(11))),
            default
        );

        Assert.Equal((1, 1, 1), (status.Pending, status.UnderReview, status.Overdue));
        Assert.Equal(Now, status.OldestPendingRequestedAtUtc);
        var failure = Assert.Single(status.LastFailures);
        Assert.Equal(("timed_out", 1), (failure.Code, failure.Count));
        Assert.All(
            typeof(VehiclePhotoSweepStatusResponse).GetProperties(),
            p => Assert.DoesNotContain("FileId", p.Name, StringComparison.Ordinal)
        );
    }

    [Fact]
    public void Access_log_requires_content_metadata_read() =>
        Assert.Equal(
            [PlatformPermissions.ContentMetadataRead],
            Permissions(nameof(MobilePlatformOperationsController.StaffMileageAccess))
        );

    [Fact]
    public void Photo_sweep_requires_system_health_read() =>
        Assert.Equal(
            [PlatformPermissions.SystemHealthRead],
            Permissions(nameof(MobilePlatformOperationsController.VehiclePhotoSweep))
        );

    private static string[] Permissions(string action) =>
        typeof(MobilePlatformOperationsController)
            .GetCustomAttributes<HasPermissionAttribute>(inherit: true)
            .Concat(
                typeof(MobilePlatformOperationsController)
                    .GetMethod(action)!
                    .GetCustomAttributes<HasPermissionAttribute>(inherit: true)
            )
            .Select(a => a.Policy![HasPermissionAttribute.PolicyPrefix.Length..])
            .ToArray();
}
