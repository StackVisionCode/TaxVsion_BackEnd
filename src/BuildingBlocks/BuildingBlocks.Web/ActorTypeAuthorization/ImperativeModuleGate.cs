using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;

namespace BuildingBlocks.Web.ActorTypeAuthorization;

/// <summary>
/// Variante de la comprobación imperativa del permiso que pasa por la misma decisión de módulo que
/// <c>[HasPermission]</c> (PB-03). Se adopta endpoint a endpoint donde el permiso se comprueba en el cuerpo del
/// método; las operaciones de salida (desconectar, cancelar, descargar lo propio) siguen con la comprobación
/// simple. La sobrecarga existente de <see cref="IUserPermissionsSource"/> no cambia.
/// </summary>
public static class ImperativeModuleGate
{
    /// <summary>
    /// <c>false</c> sin el permiso. Con el permiso y sin el módulo en el plan: registra (log-only) o lanza
    /// <see cref="BuildingBlocks.Results.ModuleUnavailableException"/> (403 <c>Authz.ModuleUnavailable</c>).
    /// </summary>
    public static async Task<bool> HasPermissionAndModuleAsync(
        this IUserPermissionsSource source,
        HttpContext httpContext,
        string permission,
        CancellationToken ct = default
    )
    {
        if (!await source.HasPermissionAsync(httpContext.User, permission, ct))
            return false;

        await ModuleGateDecision.ApplyAsync(
            httpContext,
            httpContext.User,
            permission,
            httpContext.RequestServices.GetService<AuthorizationMetrics>()
        );
        return true;
    }
}
