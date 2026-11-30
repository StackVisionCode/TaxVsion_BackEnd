namespace BuildingBlocks.RateLimiting;

/// <summary>
/// Para procesos automáticos y endpoints anónimos: ¿la oficina tiene esta feature? Equivalente de
/// <see cref="TenantModuleAccess"/> para claves <c>Feature</c>, con el modo de fallo de cada clave.
/// </summary>
public interface ITenantFeatureAccess
{
    Task<bool> HasFeatureAsync(Guid tenantId, string key, CancellationToken ct = default);
}
