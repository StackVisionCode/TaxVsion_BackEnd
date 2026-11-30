using BuildingBlocks.Entitlements;

namespace BuildingBlocks.RateLimiting;

/// <summary>
/// Decide una feature con la foto local y el registro de claves. Sin proyección o sin la clave en la foto
/// manda el modo de fallo de la clave: <c>Closed</c> deniega (nunca se da una feature por falta de dato),
/// <c>Open</c> deja pasar. Una clave que no es una feature registrada se deniega.
/// </summary>
public sealed class TenantFeatureAccess(ITenantEntitlementValuesReader reader) : ITenantFeatureAccess
{
    public async Task<bool> HasFeatureAsync(Guid tenantId, string key, CancellationToken ct = default)
    {
        var descriptor = EntitlementKeyRegistry.Find(key);
        if (descriptor is not { Kind: EntitlementKind.Feature })
            return false;

        var values = await reader.GetEntitlementValuesAsync(tenantId, ct);
        if (values is null || !values.TryGetValue(key, out var raw))
            return descriptor.FailureMode == EntitlementFailureMode.Open;

        var value = EntitlementValue.Parse(raw);
        return value.IsSuccess && value.Value.State == EntitlementValueState.Enabled;
    }
}
