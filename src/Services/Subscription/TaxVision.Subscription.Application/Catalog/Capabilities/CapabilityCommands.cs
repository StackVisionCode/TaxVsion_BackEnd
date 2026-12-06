using BuildingBlocks.Messaging.PlatformIntegrationEvents;

namespace TaxVision.Subscription.Application.Catalog.Capabilities;

/// <summary>Acciones de la auditoría del catálogo; la de operador las publica como <c>catalog.</c> + acción.</summary>
public static class CapabilityActions
{
    public const string Paused = "capability.paused";
    public const string Resumed = "capability.resumed";
}

/// <summary>Pausa una capacidad para toda la plataforma ("Coming soon"). Motivo obligatorio.</summary>
public sealed record PauseCapabilityCommand(
    string Key,
    string? Reason,
    Guid ActorUserId,
    PlatformOperatorStamp? Operator = null
);

/// <summary>Vuelve a dejar disponible una capacidad pausada. Motivo obligatorio.</summary>
public sealed record ResumeCapabilityCommand(
    string Key,
    string? Reason,
    Guid ActorUserId,
    PlatformOperatorStamp? Operator = null
);

/// <summary>Recorre las oficinas por keyset después de pausar o reanudar; cola local durable.</summary>
public sealed record SyncCapabilityPauseCommand(Guid AfterTenantId = default);

/// <summary>Alinea los add-ons de una oficina con las capacidades pausadas y recalcula su foto.</summary>
public sealed record SyncTenantCapabilityPauseCommand(Guid TenantId);
