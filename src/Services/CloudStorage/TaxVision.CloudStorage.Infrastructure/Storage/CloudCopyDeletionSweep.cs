using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using TaxVision.CloudStorage.Domain.Providers;
using TaxVision.CloudStorage.Infrastructure.Persistence;

namespace TaxVision.CloudStorage.Infrastructure.Storage;

/// <summary>
/// CN-08 (D-17): una copia en la nube cuyo archivo ya no existe en TaxOffix (papelera vaciada o purgada) se borra
/// en el proveedor. La oficina puede apagarlo (<see cref="TenantStoragePolicy.DeleteCloudCopies"/>). Un fallo
/// suma un intento y se reintenta en la siguiente vuelta; nunca frena el borrado en TaxOffix.
/// </summary>
public sealed class CloudCopyDeletionSweep(
    CloudStorageDbContext db,
    IEnumerable<IStoragePolicyProviderAdapter> adapters,
    ILogger<CloudCopyDeletionSweep> logger
)
{
    /// <summary>Tras estos intentos la copia deja de reintentarse; la fila queda como registro.</summary>
    public const int MaxAttempts = 24;

    private const int BatchSize = 200;

    /// <summary>Copias borradas en el proveedor en esta vuelta.</summary>
    public async Task<int> RunOnceAsync(DateTime nowUtc, CancellationToken ct)
    {
        var orphans = await db
            .CloudFileCopies.IgnoreQueryFilters()
            .Where(copy =>
                copy.DeleteAttempts < MaxAttempts
                && !db.Files.IgnoreQueryFilters().Any(file => file.TenantId == copy.TenantId && file.Id == copy.FileId)
            )
            .OrderBy(copy => copy.LastDeleteAttemptAtUtc)
            .Take(BatchSize)
            .ToListAsync(ct);

        var deleted = 0;
        foreach (var copy in orphans)
        {
            if (await DeleteAsync(copy, nowUtc, ct))
                deleted++;
            // Una unidad por copia: un fallo no arrastra a las demás.
            await db.SaveChangesAsync(ct);
        }
        return deleted;
    }

    private async Task<bool> DeleteAsync(TenantCloudFileCopy copy, DateTime nowUtc, CancellationToken ct)
    {
        var policy = await db
            .StoragePolicies.IgnoreQueryFilters()
            .SingleOrDefaultAsync(x => x.TenantId == copy.TenantId, ct);
        if (policy is { DeleteCloudCopies: false })
        {
            db.CloudFileCopies.Remove(copy);
            return false;
        }

        var connection = await db
            .CloudConnections.IgnoreQueryFilters()
            .SingleOrDefaultAsync(x => x.TenantId == copy.TenantId && x.Provider == copy.Provider, ct);
        // Suspended y Paused guardan el token sin usarlo: la copia espera a que se reactive o se revoque.
        if (connection is { State: CloudConnectionState.Suspended or CloudConnectionState.Paused })
            return false;
        if (connection is not { IsActive: true })
        {
            logger.LogWarning(
                "Cloud copy {CopyId} of tenant {TenantId} was left in {Provider}: the connection is gone.",
                copy.Id,
                copy.TenantId,
                copy.Provider
            );
            db.CloudFileCopies.Remove(copy);
            return false;
        }

        var adapter = adapters.FirstOrDefault(x => x.ProviderId == copy.Provider);
        if (adapter is null)
            return false;
        try
        {
            await adapter.DeleteCopyAsync(copy, ct);
            db.CloudFileCopies.Remove(copy);
            return true;
        }
        catch (Exception exception) when (exception is not OperationCanceledException || !ct.IsCancellationRequested)
        {
            copy.RecordDeleteFailure(exception.Message, nowUtc);
            logger.LogWarning(
                exception,
                "Deleting cloud copy {CopyId} of tenant {TenantId} in {Provider} failed (attempt {Attempt}); retried next run.",
                copy.Id,
                copy.TenantId,
                copy.Provider,
                copy.DeleteAttempts
            );
            return false;
        }
    }
}
