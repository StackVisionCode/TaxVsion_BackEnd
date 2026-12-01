using BuildingBlocks.Messaging.SubscriptionIntegrationEvents;

namespace TaxVision.CloudStorage.Infrastructure.Quotas;

/// <summary>
/// Inv. 08 F3: el cupo vendible de CloudStorage siempre se hace cumplir (el espacio se reserva al subir y se niega sin cupo); no tiene interruptor. Se anuncia
/// como <c>Enforce</c> al arrancar para que Subscription deje publicar sus add-ons.
/// </summary>
public static class CloudStorageQuotaModes
{
    /// <summary>Desde cuándo el modo es este (fijo: no cambia).</summary>
    public static readonly DateTime EnforcedSinceUtc = new(2026, 12, 1, 0, 0, 0, DateTimeKind.Utc);

    public static QuotaModeAnnouncement[] Current { get; } =
    [new("storage.max_bytes", "CloudStorage", QuotaEnforcementModeChangedIntegrationEvent.Enforce, EnforcedSinceUtc)];
}
