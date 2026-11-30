namespace TaxVision.Notification.Application.Abstractions;

/// <summary>
/// Cuenta de portal activa de un cliente: si su usuario está inactivo, su preferencia guardada por canal para la
/// categoría de la campaña (null = sin fila) y sus dispositivos frescos por plataforma.
/// </summary>
public sealed record PortalReachabilityFacts(
    Guid CustomerId,
    bool UserInactive,
    bool? PushPreference,
    bool? InAppPreference,
    int FreshWebDevices,
    int FreshMobileDevices
);
