namespace TaxVision.Subscription.Application.Abstractions;

/// <summary>Estado administrativo de una oficina según Tenant (la fuente de verdad) y su versión.</summary>
public sealed record TenantDirectoryStatus(Guid TenantId, string Status, bool IsActive, long? Version);

/// <summary>
/// Lee el directorio M2M de Tenant (<c>GET internal/tenants/directory</c>) para la reconciliación diaria. Devuelve null
/// si Tenant no responde: nunca lanza.
/// </summary>
public interface ITenantStatusDirectory
{
    Task<IReadOnlyList<TenantDirectoryStatus>?> ListPageAsync(int page, int size, CancellationToken ct = default);
}
