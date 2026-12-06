using Microsoft.EntityFrameworkCore;
using TaxVision.CloudStorage.Application.Administration;
using TaxVision.CloudStorage.Domain.Files;

namespace TaxVision.CloudStorage.Infrastructure.Persistence.Repositories;

/// <summary>Cross-tenant a propósito (consulta de plataforma): el filtro de oficina va explícito.</summary>
public sealed class ProblemFilesReader(CloudStorageDbContext db) : IProblemFilesReader
{
    public async Task<ProblemFileCounts> CountAsync(Guid? tenantId, DateTime stuckBeforeUtc, CancellationToken ct)
    {
        var rows = await Scoped(tenantId)
            .Where(file =>
                file.Status == FileStatus.Infected
                || file.Status == FileStatus.ScanFailed
                || (
                    (file.Status == FileStatus.PendingScan || file.Status == FileStatus.Scanning)
                    && (file.ScanQueuedAtUtc ?? file.CreatedAtUtc) <= stuckBeforeUtc
                )
            )
            .GroupBy(file => file.Status)
            .Select(group => new
            {
                Status = group.Key,
                Count = group.Count(),
                Bytes = group.Sum(file => file.SizeBytes),
            })
            .ToListAsync(ct);

        int CountOf(params FileStatus[] statuses) => rows.Where(r => statuses.Contains(r.Status)).Sum(r => r.Count);
        long BytesOf(params FileStatus[] statuses) => rows.Where(r => statuses.Contains(r.Status)).Sum(r => r.Bytes);

        return new ProblemFileCounts(
            CountOf(FileStatus.Infected),
            BytesOf(FileStatus.Infected),
            CountOf(FileStatus.ScanFailed),
            BytesOf(FileStatus.ScanFailed),
            CountOf(FileStatus.PendingScan, FileStatus.Scanning),
            BytesOf(FileStatus.PendingScan, FileStatus.Scanning)
        );
    }

    public async Task<IReadOnlyList<ProblemFileItem>> ListAsync(
        ProblemFileKind kind,
        Guid? tenantId,
        DateTime stuckBeforeUtc,
        int take,
        CancellationToken ct
    )
    {
        var query = Scoped(tenantId);
        query = kind switch
        {
            ProblemFileKind.Infected => query.Where(file => file.Status == FileStatus.Infected),
            ProblemFileKind.ScanFailed => query.Where(file => file.Status == FileStatus.ScanFailed),
            ProblemFileKind.StuckScan => query.Where(file =>
                (file.Status == FileStatus.PendingScan || file.Status == FileStatus.Scanning)
                && (file.ScanQueuedAtUtc ?? file.CreatedAtUtc) <= stuckBeforeUtc
            ),
            _ => query.Where(_ => false),
        };

        var rows = await query
            .OrderByDescending(file => file.ScannedAtUtc ?? file.ScanQueuedAtUtc ?? file.CreatedAtUtc)
            .Take(take)
            .Select(file => new
            {
                file.Id,
                file.TenantId,
                file.Status,
                file.SizeBytes,
                file.CreatedAtUtc,
                Since = kind == ProblemFileKind.StuckScan
                    ? file.ScanQueuedAtUtc ?? file.CreatedAtUtc
                    : file.ScannedAtUtc,
                file.ScanAttemptCount,
            })
            .ToListAsync(ct);

        return rows.Select(row => new ProblemFileItem(
                row.Id,
                row.TenantId,
                kind.ToString(),
                row.Status.ToString(),
                row.SizeBytes,
                row.CreatedAtUtc,
                row.Since,
                row.ScanAttemptCount
            ))
            .ToList();
    }

    private IQueryable<FileObject> Scoped(Guid? tenantId) =>
        db.Files.IgnoreQueryFilters().AsNoTracking().Where(file => tenantId == null || file.TenantId == tenantId);
}
