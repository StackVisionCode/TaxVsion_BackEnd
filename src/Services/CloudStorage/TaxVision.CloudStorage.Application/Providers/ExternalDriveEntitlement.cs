using BuildingBlocks.Entitlements;
using BuildingBlocks.Results;
using TaxVision.CloudStorage.Application.Abstractions;
using TaxVision.CloudStorage.Domain.Providers;

namespace TaxVision.CloudStorage.Application.Providers;

/// <summary>
/// Única puerta de «¿esta oficina puede usar External Drive ahora?» (<c>feature.external_drive</c>). La consultan el
/// inicio de OAuth, el callback, la política, cada copia y cada respaldo. Lee la proyección local; ausente (sin
/// proyección o sin la clave en la foto) = valor de plataforma True, hasta que una edición fije otro valor.
/// </summary>
public sealed class ExternalDriveEntitlement(ITenantCloudConnectionRepository connections)
{
    public const string FeatureKey = "feature.external_drive";

    /// <summary>Decide con la foto de derechos: sin acceso a la suscripción o con la feature apagada, no.</summary>
    public static ExternalDriveVerdict Evaluate(
        IReadOnlyDictionary<string, string> values,
        bool? grantsAccess,
        string subscriptionStatus
    )
    {
        // Un mensaje viejo sin GrantsAccess sigue la regla anterior (estado Suspended).
        if (!(grantsAccess ?? subscriptionStatus != "Suspended"))
            return new(false, CloudConnectionStateReason.SubscriptionSuspended);
        if (!values.TryGetValue(FeatureKey, out var raw))
            return new(true, null);
        var value = EntitlementValue.Parse(raw);
        return value.IsSuccess && value.Value.State == EntitlementValueState.Enabled
            ? new(true, null)
            : new(false, CloudConnectionStateReason.EntitlementLost);
    }

    public async Task<bool> IsEntitledAsync(Guid tenantId, CancellationToken ct) =>
        (await connections.GetExternalDriveAccessAsync(tenantId, ct))?.Entitled ?? true;

    public async Task<Result> EnsureEntitledAsync(Guid tenantId, CancellationToken ct) =>
        await IsEntitledAsync(tenantId, ct)
            ? Result.Success()
            : Result.Failure(EntitlementErrors.FeatureUnavailable(FeatureKey));
}
