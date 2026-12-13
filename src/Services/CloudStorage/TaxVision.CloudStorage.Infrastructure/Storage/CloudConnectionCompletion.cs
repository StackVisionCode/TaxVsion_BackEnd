using Microsoft.EntityFrameworkCore;
using TaxVision.CloudStorage.Domain.Providers;
using TaxVision.CloudStorage.Infrastructure.Persistence;

namespace TaxVision.CloudStorage.Infrastructure.Storage;

/// <summary>
/// Último paso del callback OAuth, igual en los tres proveedores: reemplaza la conexión anterior, deja auditoría y, si
/// la política de copias apunta a un proveedor sin conexión Active, la pasa al que se acaba de conectar.
/// </summary>
public sealed class CloudConnectionCompletion(CloudStorageDbContext db)
{
    public async Task SaveAsync(
        CloudProviderOAuthState state,
        string provider,
        string email,
        string protectedRefreshToken,
        CancellationToken ct,
        string? grantedScopes = null,
        string? clientId = null
    )
    {
        var old = await db
            .CloudConnections.IgnoreQueryFilters()
            .SingleOrDefaultAsync(x => x.TenantId == state.TenantId && x.Provider == provider, ct);
        if (old is not null)
        {
            if (old.Replace(state.InitiatedByUserId.ToString(), DateTime.UtcNow) is { IsSuccess: true } replaced)
                db.CloudConnectionAuditEntries.Add(replaced.Value);
            db.CloudConnections.Remove(old);
        }
        // Las carpetas guardadas son de la cuenta anterior: la nueva las resuelve de nuevo.
        db.CloudFolders.RemoveRange(
            await db
                .CloudFolders.IgnoreQueryFilters()
                .Where(x => x.TenantId == state.TenantId && x.Provider == provider)
                .ToListAsync(ct)
        );
        var connection = TenantCloudConnection.Connect(
            state.TenantId,
            provider,
            email,
            protectedRefreshToken,
            state.InitiatedByUserId,
            grantedScopes,
            clientId
        );
        db.CloudConnections.Add(connection);
        db.CloudConnectionAuditEntries.Add(
            CloudConnectionAuditEntry.ForConnect(connection, state.InitiatedByUserId.ToString())
        );
        await MovePolicyAsync(state.TenantId, provider, ct);
        await db.SaveChangesAsync(ct);
    }

    // Antes lo hacía el CRM con un PUT previo; ahora la política no admite un proveedor sin conexión Active.
    private async Task MovePolicyAsync(Guid tenantId, string provider, CancellationToken ct)
    {
        var policy = await db
            .StoragePolicies.IgnoreQueryFilters()
            .SingleOrDefaultAsync(x => x.TenantId == tenantId, ct);
        if (policy is null || policy.Mode == "crm" || policy.ProviderId == provider)
            return;
        var policyProviderActive = await db
            .CloudConnections.IgnoreQueryFilters()
            .AnyAsync(
                x =>
                    x.TenantId == tenantId && x.Provider == policy.ProviderId && x.State == CloudConnectionState.Active,
                ct
            );
        if (!policyProviderActive)
            policy.Configure(provider, policy.Mode, policy.BackupFrequency, policy.BackupTime, policy.BackupTimeZoneId);
    }
}
