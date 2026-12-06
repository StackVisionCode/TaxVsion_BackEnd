using BuildingBlocks.Common;
using Microsoft.EntityFrameworkCore;
using TaxVision.Mobile.Application.Platform;
using TaxVision.Mobile.Application.Vehicles;
using TaxVision.Mobile.Domain.Vehicles;
using TaxVision.Mobile.Infrastructure.Persistence;

namespace TaxVision.Mobile.Infrastructure.Platform;

// IgnoreQueryFilters: lecturas de plataforma (solo PlatformAdmin), cruzan oficinas a propósito.
public sealed class MobilePlatformOperationsReader(MobileDbContext db, TimeProvider clock)
    : IMobilePlatformOperationsReader
{
    public async Task<PagedResult<StaffMileageAccessAdminItem>> ListStaffMileageAccessAsync(
        ListStaffMileageAccessQuery query,
        int page,
        int size,
        CancellationToken ct
    )
    {
        var logs = db.StaffMileageAccessLogs.IgnoreQueryFilters().AsNoTracking();
        if (query.TenantId is { } tenantId)
            logs = logs.Where(x => x.TenantId == tenantId);
        if (!string.IsNullOrWhiteSpace(query.Action))
            logs = logs.Where(x => x.Action == query.Action.Trim());
        if (query.FromUtc is { } from)
            logs = logs.Where(x => x.OccurredAtUtc >= from);
        if (query.ToUtc is { } to)
            logs = logs.Where(x => x.OccurredAtUtc < to);

        var total = await logs.CountAsync(ct);
        // Proyección explícita: el cliente del registro no sale.
        var items = await logs.OrderByDescending(x => x.OccurredAtUtc)
            .ThenBy(x => x.Id)
            .Skip((page - 1) * size)
            .Take(size)
            .Select(x => new StaffMileageAccessAdminItem(
                x.Id,
                x.TenantId,
                x.StaffUserId,
                x.TripId,
                x.Action,
                x.OccurredAtUtc
            ))
            .ToListAsync(ct);
        return new PagedResult<StaffMileageAccessAdminItem>(items, page, size, total);
    }

    public async Task<VehiclePhotoSweepStatusResponse> GetVehiclePhotoSweepStatusAsync(CancellationToken ct)
    {
        var cutoff = clock.GetUtcNow().UtcDateTime - VehiclePhoto.PendingTimeout;
        var vehicles = db.Vehicles.IgnoreQueryFilters().AsNoTracking();
        var waiting = vehicles.Where(x => x.Photo.PendingFileId != null && x.Photo.PendingRequestedAtUtc != null);

        var pending = await waiting.CountAsync(ct);
        var overdue = await waiting.CountAsync(x => x.Photo.PendingRequestedAtUtc <= cutoff, ct);
        var oldest = await waiting.MinAsync(x => x.Photo.PendingRequestedAtUtc, ct);
        var underReview = await vehicles.CountAsync(
            x => x.Photo.PendingFileId != null && x.Photo.PendingRequestedAtUtc == null,
            ct
        );
        // Último fallo de las fotos que ya no esperan nada.
        var failures = await vehicles
            .Where(x => x.Photo.PendingFileId == null && x.Photo.LastFailure != null)
            .GroupBy(x => x.Photo.LastFailure)
            .Select(g => new { Failure = g.Key, Count = g.Count() })
            .ToListAsync(ct);

        return new VehiclePhotoSweepStatusResponse(
            pending,
            underReview,
            overdue,
            oldest,
            failures
                .Select(f => new VehiclePhotoFailureCount(
                    VehiclePhotoResponse.FailureCodeOf(f.Failure) ?? "unknown",
                    f.Count
                ))
                .OrderByDescending(f => f.Count)
                .ThenBy(f => f.Code, StringComparer.Ordinal)
                .ToList(),
            (int)VehiclePhoto.PendingTimeout.TotalMinutes
        );
    }
}
