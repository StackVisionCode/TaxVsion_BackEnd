namespace TaxVision.CloudStorage.Domain.Providers;

/// <summary>Por qué una conexión cambió de estado. Viaja al CRM y a la auditoría.</summary>
public enum CloudConnectionStateReason
{
    /// <summary>El plan, el add-on o la excepción ya no incluyen External Drive.</summary>
    EntitlementLost = 1,

    /// <summary>La suscripción no da acceso (impago, suspensión o cierre).</summary>
    SubscriptionSuspended = 2,

    /// <summary>Venció la gracia sin recuperar el derecho.</summary>
    GraceExpired = 3,

    /// <summary>El proveedor dejó de aceptar el token.</summary>
    ProviderRejected = 4,

    /// <summary>La oficina la desconectó.</summary>
    UserRequested = 5,

    /// <summary>Se autorizó con OAuth (solo auditoría).</summary>
    Connected = 6,

    /// <summary>Se recuperó el derecho dentro de la gracia (solo auditoría).</summary>
    EntitlementRestored = 7,

    /// <summary>D-93: quien la conectó (o su dueño) fue retirado o desactivado.</summary>
    ConnectorLeft = 8,

    /// <summary>D-93: un administrador la reanudó (solo auditoría).</summary>
    ResumedByOffice = 9,

    /// <summary>Se volvió a conectar y la conexión nueva ocupó su lugar (solo auditoría).</summary>
    Replaced = 10,
}
