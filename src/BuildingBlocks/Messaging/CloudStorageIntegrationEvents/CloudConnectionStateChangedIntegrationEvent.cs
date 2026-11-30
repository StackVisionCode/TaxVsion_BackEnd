using Wolverine.Attributes;

namespace BuildingBlocks.Messaging.CloudStorageIntegrationEvents;

/// <summary>
/// Aviso a los administradores del almacenamiento (<see cref="AudiencePermission"/>) sobre una conexión de External
/// Drive: se suspendió, faltan 7 días para revocarla, se revocó al vencer la gracia, o el proveedor rechazó el token.
/// CloudStorage lo publica después de guardar la transición. Nunca se borran archivos en la nube externa.
/// </summary>
[MessageIdentity("cloudstorage.connection_state_changed.v1")]
public sealed record CloudConnectionStateChangedIntegrationEvent : IntegrationEvent
{
    public required Guid ConnectionId { get; init; }

    /// <summary>"google-drive", "onedrive" o "dropbox".</summary>
    public required string Provider { get; init; }
    public required string AccountEmail { get; init; }

    /// <summary>"Suspended", "GraceEnding", "Revoked" o "ProviderRejected".</summary>
    public required string Notice { get; init; }

    /// <summary>Estado de la conexión tras el cambio: "Suspended" o "Revoked".</summary>
    public required string State { get; init; }

    /// <summary>"EntitlementLost", "SubscriptionSuspended", "GraceExpired" o "ProviderRejected".</summary>
    public required string Reason { get; init; }

    /// <summary>Hasta cuándo se puede restaurar sin volver a autorizar (solo Suspended y GraceEnding).</summary>
    public DateTime? GraceEndsAtUtc { get; init; }

    /// <summary>Permiso de la audiencia a avisar (administración del almacenamiento).</summary>
    public required string AudiencePermission { get; init; }
    public required DateTime ChangedAtUtc { get; init; }
}
