using Microsoft.EntityFrameworkCore;
using TaxVision.CloudStorage.Application.Exports;
using TaxVision.CloudStorage.Domain.Files;

namespace TaxVision.CloudStorage.Infrastructure.Persistence.Repositories;

/// <summary>
/// Todos los archivos disponibles y las carpetas vivas de una oficina, proyectados (sin entidades rastreadas). El
/// tenant explícito es el límite: fuera la plataforma y las demás oficinas.
/// </summary>
public sealed class OfficeFilesExportReader(CloudStorageDbContext db) : IOfficeFilesExportReader
{
    public async Task<IReadOnlyList<OfficeExportFile>> ListAvailableFilesAsync(Guid tenantId, CancellationToken ct) =>
        await db
            .Files.IgnoreQueryFilters()
            .AsNoTracking()
            .Where(file => file.TenantId == tenantId && file.Status == FileStatus.Available)
            .OrderBy(file => file.CreatedAtUtc)
            .ThenBy(file => file.Id)
            .Select(file => new OfficeExportFile(
                file.Id,
                file.FolderId,
                file.OwnerType,
                file.OwnerId,
                file.FolderType,
                file.SourceResourceType,
                file.ObjectKey,
                file.OriginalName,
                file.SizeBytes,
                file.ChecksumSha256,
                file.CreatedAtUtc
            ))
            .ToListAsync(ct);

    public async Task<IReadOnlyList<OfficeExportFolder>> ListFoldersAsync(Guid tenantId, CancellationToken ct) =>
        await db
            .Folders.IgnoreQueryFilters()
            .AsNoTracking()
            .Where(folder => folder.TenantId == tenantId && folder.SoftDeletedAtUtc == null)
            .Select(folder => new OfficeExportFolder(folder.Id, folder.RelativePath))
            .ToListAsync(ct);
}
