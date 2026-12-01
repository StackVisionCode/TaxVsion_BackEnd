using BuildingBlocks.Tenancy;
using Wolverine.Attributes;

namespace BuildingBlocks.Messaging.SubscriptionIntegrationEvents;

/// <summary>
/// Inv. 08 F3: modo con que el servicio dueño hace cumplir un cupo vendible (<c>Off</c>, <c>Measure</c>, <c>Enforce</c>).
/// Lo publica ese servicio por el outbox al cambiar el modo y al arrancar (siembra la proyección). Subscription lo
/// proyecta por clave y no publica un add-on de un cupo que no está en <c>Enforce</c>. Es de toda la plataforma:
/// <see cref="IntegrationEvent.TenantId"/> va con <see cref="PlatformTenant.Id"/>. <see cref="ChangedAtUtc"/> ordena los
/// avisos (el consumidor descarta uno más viejo). Contrato aditivo.
/// </summary>
[MessageIdentity("subscription.quota_enforcement_mode_changed.v1")]
public sealed record QuotaEnforcementModeChangedIntegrationEvent : IntegrationEvent
{
    public const string Off = "Off";
    public const string Measure = "Measure";
    public const string Enforce = "Enforce";

    /// <summary>Clave del registro de entitlements (p. ej. <c>signature.requests_per_period</c>).</summary>
    public required string Key { get; init; }

    /// <summary>Servicio que hace cumplir el cupo.</summary>
    public required string OwnerContext { get; init; }

    public required string Mode { get; init; }

    public required DateTime ChangedAtUtc { get; init; }

    /// <summary>El aviso de un cupo, sellado con el tenant de plataforma.</summary>
    public static QuotaEnforcementModeChangedIntegrationEvent For(
        string key,
        string ownerContext,
        string mode,
        DateTime changedAtUtc,
        string? correlationId = null
    ) =>
        new()
        {
            TenantId = PlatformTenant.Id,
            Key = key,
            OwnerContext = ownerContext,
            Mode = mode,
            ChangedAtUtc = changedAtUtc,
            CorrelationId = correlationId ?? string.Empty,
        };
}
