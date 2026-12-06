using BuildingBlocks.ActorTypeAuthorization;
using Microsoft.AspNetCore.Mvc;

namespace TaxVision.Tenant.Api.Common;

/// <summary>
/// Rutas de oficina (V2-F5-L04): el {tenantId} de la ruta tiene que ser el del token, también para un operador. La
/// consola opera otra oficina por las rutas platform/tenants/{tenantId}/…
/// </summary>
internal static class OfficeTenantRoute
{
    public static bool IsOwnTenant(this ControllerBase controller, Guid requestedTenantId) =>
        requestedTenantId != Guid.Empty
        && controller.User.TryGetTenantId(out var tokenTenantId)
        && tokenTenantId == requestedTenantId;
}
