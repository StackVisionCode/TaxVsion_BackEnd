namespace BuildingBlocks.RateLimiting;

/// <summary>
/// Lee la foto de entitlements de una oficina desde la proyección local del servicio (alimentada por
/// <c>TenantEntitlementsChangedIntegrationEvent.EntitlementValues</c>). Cada servicio que adopte
/// <see cref="ITenantFeatureAccess"/> lo implementa en su Infrastructure.
/// </summary>
public interface ITenantEntitlementValuesReader
{
    /// <summary>Clave → valor de la foto, o <c>null</c> si aún no hay proyección para la oficina.</summary>
    Task<IReadOnlyDictionary<string, string>?> GetEntitlementValuesAsync(Guid tenantId, CancellationToken ct = default);
}
