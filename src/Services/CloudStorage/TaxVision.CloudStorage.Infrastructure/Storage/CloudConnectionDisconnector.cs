using Microsoft.EntityFrameworkCore;
using TaxVision.CloudStorage.Application.Abstractions;
using TaxVision.CloudStorage.Domain.Providers;
using TaxVision.CloudStorage.Infrastructure.Persistence;

namespace TaxVision.CloudStorage.Infrastructure.Storage;

/// <summary>
/// Desconectar (operación de salida, nunca se bloquea por falta de derecho): revoca en el proveedor cuando se puede,
/// borra la credencial y la fila, olvida sus carpetas y deja auditoría con el usuario. No toca archivos externos.
/// </summary>
public sealed class CloudConnectionDisconnector(CloudStorageDbContext db, ICloudProviderTokenRevoker revoker)
{
    public async Task DisconnectAsync(Guid tenantId, string provider, Guid? actorUserId, CancellationToken ct)
    {
        var connection = await db
            .CloudConnections.IgnoreQueryFilters()
            .SingleOrDefaultAsync(x => x.TenantId == tenantId && x.Provider == provider, ct);
        if (connection is null)
            return;
        // Una revocada ya no tiene token: solo se retira la fila.
        var outcome = connection.HoldsToken
            ? await revoker.RevokeAsync(provider, connection.ProtectedRefreshToken, connection.ClientId, ct)
            : CloudProviderRevocationOutcome.Failed;
        var actor =
            actorUserId is { } userId && userId != Guid.Empty
                ? userId.ToString()
                : CloudConnectionAuditEntry.SystemActor;
        var disconnected = connection.Disconnect(actor, DateTime.UtcNow);
        if (disconnected.IsSuccess)
        {
            disconnected.Value.AddDetail($"provider-revocation:{outcome}");
            db.CloudConnectionAuditEntries.Add(disconnected.Value);
        }
        db.CloudConnections.Remove(connection);
        db.CloudFolders.RemoveRange(
            await db
                .CloudFolders.IgnoreQueryFilters()
                .Where(x => x.TenantId == tenantId && x.Provider == provider)
                .ToListAsync(ct)
        );
        await db.SaveChangesAsync(ct);
    }
}
