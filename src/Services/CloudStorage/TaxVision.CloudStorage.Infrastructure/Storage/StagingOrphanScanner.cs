using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using Minio;
using Minio.DataModel.Args;
using TaxVision.CloudStorage.Application.Administration;
using TaxVision.CloudStorage.Application.Configuration;
using TaxVision.CloudStorage.Application.Files.Staging;
using TaxVision.CloudStorage.Infrastructure.Persistence;

namespace TaxVision.CloudStorage.Infrastructure.Storage;

/// <summary>Objeto de un bucket: clave, tamaño y última modificación.</summary>
public sealed record StoredObjectEntry(string Key, long SizeBytes, DateTime LastModifiedUtc);

/// <summary>Lista objetos de un bucket por prefijo.</summary>
public interface IStagingObjectLister
{
    IAsyncEnumerable<StoredObjectEntry> ListAsync(string bucket, string prefix, CancellationToken ct);
}

public sealed class MinioStagingObjectLister(IMinioClient client) : IStagingObjectLister
{
    public async IAsyncEnumerable<StoredObjectEntry> ListAsync(
        string bucket,
        string prefix,
        [System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken ct
    )
    {
        await foreach (
            var item in client.ListObjectsEnumAsync(
                new ListObjectsArgs().WithBucket(bucket).WithPrefix(prefix).WithRecursive(true),
                ct
            )
        )
        {
            if (item.IsDir)
                continue;
            yield return new StoredObjectEntry(
                item.Key,
                (long)item.Size,
                item.LastModifiedDateTime?.ToUniversalTime() ?? DateTime.MinValue
            );
        }
    }
}

/// <summary>
/// Huérfano: objeto de la zona temporal de servicio más viejo que el plazo y sin archivo registrado con su id
/// (el alta copia y borra el original, así que un objeto con archivo no queda aquí).
/// </summary>
public sealed class StagingOrphanScanner(
    IStagingObjectLister lister,
    CloudStorageDbContext db,
    IOptions<CloudStorageOptions> options
) : IStagingOrphanScanner
{
    public async Task<IReadOnlyList<StagingOrphan>> ListAsync(DateTime olderThanUtc, int max, CancellationToken ct)
    {
        var candidates = new List<StagingOrphan>();
        foreach (var target in ServiceFileStaging.AllTargets)
        {
            await foreach (var entry in lister.ListAsync(options.Value.TempBucket, target.Prefix + "/", ct))
            {
                if (candidates.Count >= max)
                    break;
                if (entry.LastModifiedUtc > olderThanUtc)
                    continue;
                if (ServiceFileStaging.TryParseObjectKey(target, entry.Key, out var tenantId, out var fileId))
                    candidates.Add(
                        new StagingOrphan(tenantId, fileId, entry.Key, entry.SizeBytes, entry.LastModifiedUtc)
                    );
            }
        }

        if (candidates.Count == 0)
            return [];

        // Cross-tenant a propósito: solo se pregunta si el id existe.
        var ids = candidates.Select(candidate => candidate.FileId).ToList();
        var registered = await db
            .Files.IgnoreQueryFilters()
            .AsNoTracking()
            .Where(file => ids.Contains(file.Id))
            .Select(file => file.Id)
            .ToListAsync(ct);
        var known = registered.ToHashSet();
        return candidates.Where(candidate => !known.Contains(candidate.FileId)).ToList();
    }
}
