using Microsoft.EntityFrameworkCore;
using TaxVision.CloudStorage.Application.Quotas;
using TaxVision.CloudStorage.Domain.Files;
using TaxVision.CloudStorage.Domain.Quotas;

namespace TaxVision.CloudStorage.Infrastructure.Persistence.Repositories;

public sealed class HeldFileRepository(CloudStorageDbContext db) : IHeldFileRepository
{
    public void Add(HeldFile held) => db.HeldFiles.Add(held);

    public void Remove(HeldFile held) => db.HeldFiles.Remove(held);

    public Task<HeldFile?> GetAsync(Guid tenantId, Guid fileId, CancellationToken ct) =>
        db.HeldFiles.IgnoreQueryFilters().SingleOrDefaultAsync(h => h.TenantId == tenantId && h.Id == fileId, ct);

    public Task<long> SumRecordingBytesAsync(Guid tenantId, CancellationToken ct) =>
        db
            .HeldFiles.IgnoreQueryFilters()
            .Where(h =>
                h.TenantId == tenantId
                && (
                    h.FolderType == FolderType.Recordings
                    || h.FolderType == FolderType.RecordingTracks
                    || h.FolderType == FolderType.Transcripts
                )
            )
            .SumAsync(h => h.SizeBytes, ct);

    public async Task<IReadOnlyList<HeldFileRef>> ListReleasableAsync(int take, CancellationToken ct) =>
        await db
            .HeldFiles.IgnoreQueryFilters()
            .AsNoTracking()
            .Where(h =>
                db.StorageLimits.Any(l =>
                    l.TenantId == h.TenantId
                    && !l.IsSuspended
                    && (
                        h.ReservedBytes >= h.SizeBytes
                        || l.UsedBytes + l.ReservedBytes + h.SizeBytes - h.ReservedBytes <= l.MaxBytes
                    )
                )
            )
            .OrderBy(h => h.Priority)
            .ThenBy(h => h.HeldAtUtc)
            .Take(take)
            .Select(h => new HeldFileRef(h.TenantId, h.Id))
            .ToListAsync(ct);

    public async Task<IReadOnlyList<HeldFileRef>> ListExpiredAsync(DateTime nowUtc, int take, CancellationToken ct)
    {
        var notifiedBefore = nowUtc - HeldFile.MinExpiryWarning;
        return await db
            .HeldFiles.IgnoreQueryFilters()
            .AsNoTracking()
            .Where(h => h.ExpiresAtUtc <= nowUtc && h.ExpiryNotifiedAtUtc <= notifiedBefore)
            .OrderBy(h => h.ExpiresAtUtc)
            .Take(take)
            .Select(h => new HeldFileRef(h.TenantId, h.Id))
            .ToListAsync(ct);
    }

    // Misma cuenta que TenantStorageLimit.ReviewUsageLevel, en SQL para no recorrer todas las oficinas.
    public async Task<IReadOnlyList<Guid>> ListTenantsWithAlertsAsync(DateTime nowUtc, CancellationToken ct)
    {
        var lastNoticeBefore = nowUtc - TenantStorageLimit.HeldFilesNoticeInterval;
        var expiringUntil = nowUtc + HeldFile.ExpiryWarning;
        var held = db.HeldFiles.IgnoreQueryFilters();
        return await db
            .StorageLimits.IgnoreQueryFilters()
            .AsNoTracking()
            .Where(l =>
                (
                    !l.IsSuspended
                    && l.MaxBytes > 0
                    && (
                        (
                            l.LastUsageAlertLevel < StorageUsageLevel.RunningLow
                            && (l.UsedBytes + l.ReservedBytes) * 100 >= l.MaxBytes * StorageUsageLevel.RunningLow
                        )
                        || (
                            l.LastUsageAlertLevel < StorageUsageLevel.AlmostFull
                            && (l.UsedBytes + l.ReservedBytes) * 100 >= l.MaxBytes * StorageUsageLevel.AlmostFull
                        )
                        || (
                            l.LastUsageAlertLevel < StorageUsageLevel.Full
                            && l.MaxBytes - l.UsedBytes - l.ReservedBytes <= l.MaxBytes / 100
                            && l.MaxBytes - l.UsedBytes - l.ReservedBytes <= StorageUsageLevel.FullMarginBytes
                        )
                        || (
                            l.LastUsageAlertLevel > 0
                            && (l.UsedBytes + l.ReservedBytes) * 100
                                < l.MaxBytes * (l.LastUsageAlertLevel - StorageUsageLevel.RearmPoints)
                        )
                    )
                )
                || (
                    !l.IsSuspended
                    && (l.HeldFilesNotifiedAtUtc == null || l.HeldFilesNotifiedAtUtc <= lastNoticeBefore)
                    && held.Any(h => h.TenantId == l.TenantId && h.NotifiedAtUtc == null)
                )
                || (l.HeldFilesNotifiedAtUtc != null && !held.Any(h => h.TenantId == l.TenantId))
                || held.Any(h =>
                    h.TenantId == l.TenantId && h.ExpiresAtUtc <= expiringUntil && h.ExpiryNotifiedAtUtc == null
                )
            )
            .Select(l => l.TenantId)
            .ToListAsync(ct);
    }

    public async Task<HeldFilesSummary> SummarizeAsync(Guid tenantId, CancellationToken ct)
    {
        var groups = await db
            .HeldFiles.IgnoreQueryFilters()
            .Where(h => h.TenantId == tenantId)
            .GroupBy(h => new { h.RequestingService, h.FolderType })
            .Select(g => new
            {
                g.Key.RequestingService,
                g.Key.FolderType,
                Count = g.Count(),
                Bytes = g.Sum(h => h.SizeBytes - h.ReservedBytes),
                Oldest = g.Min(h => h.HeldAtUtc),
            })
            .ToListAsync(ct);

        var recordings = groups.Where(g => HeldFilePolicy.IsRecording(g.FolderType)).Sum(g => g.Count);
        var signatures = groups
            .Where(g => !HeldFilePolicy.IsRecording(g.FolderType) && g.RequestingService == HeldFilePolicy.Signature)
            .Sum(g => g.Count);
        return new HeldFilesSummary(
            signatures,
            groups.Sum(g => g.Count) - recordings - signatures,
            recordings,
            groups.Sum(g => g.Bytes),
            groups.Count == 0 ? null : groups.Min(g => g.Oldest)
        );
    }

    public async Task<IReadOnlyList<HeldFile>> ListUnannouncedAsync(Guid tenantId, CancellationToken ct) =>
        await db
            .HeldFiles.IgnoreQueryFilters()
            .Where(h => h.TenantId == tenantId && h.NotifiedAtUtc == null)
            .ToListAsync(ct);

    public async Task<IReadOnlyList<HeldFile>> ListExpiringAsync(
        Guid tenantId,
        DateTime untilUtc,
        CancellationToken ct
    ) =>
        await db
            .HeldFiles.IgnoreQueryFilters()
            .Where(h => h.TenantId == tenantId && h.ExpiresAtUtc <= untilUtc && h.ExpiryNotifiedAtUtc == null)
            .ToListAsync(ct);
}
