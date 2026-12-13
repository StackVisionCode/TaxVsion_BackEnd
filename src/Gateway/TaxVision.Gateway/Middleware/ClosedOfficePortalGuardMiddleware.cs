using BuildingBlocks.ActorTypeAuthorization;

namespace TaxVision.Gateway.Middleware;

/// <summary>
/// CP-09 (D-91): primera barrera del token de solo descarga del cliente del portal de una oficina cerrada. Fuera de la
/// lista cerrada de <see cref="ClosedOfficePortalAccess"/> responde 403 <c>Tenant.PortalDownloadOnly</c>. CloudStorage
/// vuelve a comprobarlo (segunda barrera). Sin la marca no hace nada.
/// </summary>
public sealed class ClosedOfficePortalGuardMiddleware(RequestDelegate next)
{
    public async Task InvokeAsync(HttpContext context)
    {
        if (ClosedOfficePortalAccess.HasMark(context.User) && !Allowed(context.Request))
        {
            context.Response.StatusCode = StatusCodes.Status403Forbidden;
            await context.Response.WriteAsJsonAsync(
                new { code = ClosedOfficePortalAccess.ErrorCode, message = ClosedOfficePortalAccess.ErrorMessage },
                context.RequestAborted
            );
            return;
        }

        await next(context);
    }

    // La renovación es anónima (va por el refresh token); si el cliente adjunta el access token no debe cortarse.
    private static bool Allowed(HttpRequest request) =>
        ClosedOfficePortalAccess.IsAllowed(request.Method, request.Path.Value ?? string.Empty)
        || (
            HttpMethods.IsPost(request.Method)
            && request.Path.Equals("/auth/refresh", StringComparison.OrdinalIgnoreCase)
        );
}
