using BuildingBlocks.Results;
using Microsoft.EntityFrameworkCore;
using TaxVision.CloudStorage.Domain.Providers;
using TaxVision.CloudStorage.Infrastructure.Persistence;

namespace TaxVision.CloudStorage.Infrastructure.Storage;

/// <summary>
/// D-93: un administrador reanuda la copia que se pausó porque quien la conectó dejó la oficina. Deja auditoría con
/// el usuario. La cuenta personal de quien se fue no se reanuda: hay que reconectar o desconectar.
/// </summary>
public sealed class CloudConnectionResumer(CloudStorageDbContext db)
{
    public static readonly Error NotConnected = new(
        "CloudConnection.NotConnected",
        "This cloud provider is not connected."
    );

    public async Task<Result> ResumeAsync(Guid tenantId, string provider, Guid? actorUserId, CancellationToken ct)
    {
        // IgnoreQueryFilters: la oficina va en el predicado.
        var connection = await db
            .CloudConnections.IgnoreQueryFilters()
            .SingleOrDefaultAsync(x => x.TenantId == tenantId && x.Provider == provider, ct);
        if (connection is null)
            return Result.Failure(NotConnected);
        var actor =
            actorUserId is { } userId && userId != Guid.Empty
                ? userId.ToString()
                : CloudConnectionAuditEntry.SystemActor;
        var resumed = connection.Resume(actor, DateTime.UtcNow);
        if (resumed.IsFailure)
            return Result.Failure(resumed.Error);
        db.CloudConnectionAuditEntries.Add(resumed.Value);
        await db.SaveChangesAsync(ct);
        return Result.Success();
    }
}
