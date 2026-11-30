using TaxVision.CloudStorage.Domain.Providers;

namespace TaxVision.CloudStorage.Application.Abstractions;

/// <summary>Conexiones de nube (Drive/OneDrive/Dropbox) de la oficina: a lo sumo una por proveedor.</summary>
public interface ITenantCloudConnectionRepository
{
    /// <summary>Todas las del tenant, tracked (el retiro las marca para revisión). Son pocas: una por proveedor.</summary>
    Task<IReadOnlyList<TenantCloudConnection>> ListByTenantAsync(Guid tenantId, CancellationToken ct);

    /// <summary>
    /// Marca para borrar (sin guardar) los <c>state</c> OAuth sin consumir que inició el usuario: un retirado
    /// no debe poder terminar una conexión empezada antes del retiro. Devuelve cuántos.
    /// </summary>
    Task<int> DiscardOAuthStatesInitiatedByAsync(Guid tenantId, Guid userId, CancellationToken ct);

    /// <summary>Proyección local del derecho a External Drive (tracked); null si aún no llegó ningún cambio.</summary>
    Task<TenantExternalDriveAccess?> GetExternalDriveAccessAsync(Guid tenantId, CancellationToken ct);

    void AddExternalDriveAccess(TenantExternalDriveAccess access);

    void AddAudit(CloudConnectionAuditEntry entry);

    /// <summary>Oficinas con una gracia que vence en 7 días o menos (o ya venció) o con un aviso pendiente.</summary>
    Task<IReadOnlyList<Guid>> ListTenantsDueForSweepAsync(DateTime nowUtc, CancellationToken ct);
}
