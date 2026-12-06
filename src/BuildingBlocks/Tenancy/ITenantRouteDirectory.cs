namespace BuildingBlocks.Tenancy;

/// <summary>
/// Dice si una oficina existe para las rutas de plataforma con <c>{tenantId}</c>. Cada servicio la responde con su
/// proyección local de oficinas o, si no tiene, con el directorio interno de Tenant (M2M) y caché corta.
/// </summary>
public interface ITenantRouteDirectory
{
    Task<bool> ExistsAsync(Guid tenantId, CancellationToken ct = default);
}
