namespace TaxVision.Notification.Application.Abstractions;

/// <summary>
/// Si la oficina tiene el acceso comercial de una aplicación del cliente (<c>access.client_portal</c>,
/// <c>access.client_mobile</c>). Hasta que exista la proyección (Inv. 05) vale el valor de plataforma: permitido.
/// </summary>
public interface ITenantAppAccess
{
    Task<bool> HasAccessAsync(Guid tenantId, string accessKey, CancellationToken ct);
}
