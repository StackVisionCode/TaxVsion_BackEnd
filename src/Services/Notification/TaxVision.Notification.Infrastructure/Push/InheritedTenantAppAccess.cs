using TaxVision.Notification.Application.Abstractions;

namespace TaxVision.Notification.Infrastructure.Push;

/// <summary>
/// Valor de plataforma mientras las claves <c>access.*</c> no llegan a la foto (Inv. 04 F7 / Inv. 05): toda oficina
/// tiene acceso, así que desplegar no cambia a quién llega un Push. Se sustituye por la proyección cuando exista.
/// </summary>
public sealed class InheritedTenantAppAccess : ITenantAppAccess
{
    public Task<bool> HasAccessAsync(Guid tenantId, string accessKey, CancellationToken ct) => Task.FromResult(true);
}
