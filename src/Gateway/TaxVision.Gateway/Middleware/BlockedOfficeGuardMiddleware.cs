using BuildingBlocks.ActorTypeAuthorization;

namespace TaxVision.Gateway.Middleware;

/// <summary>
/// Oficina bloqueada por no pagar: su administrador solo usa la pantalla de bloqueo (pagar, pedir la exportación y
/// salir). Fuera de la lista cerrada de <see cref="BlockedOfficeAccess"/> responde 403 <c>Auth.SubscriptionInactive</c>.
/// </summary>
public sealed class BlockedOfficeGuardMiddleware(RequestDelegate next)
{
    public async Task InvokeAsync(HttpContext context)
    {
        if (
            BlockedOfficeAccess.IsRestricted(context.User)
            && !BlockedOfficeAccess.IsAllowed(
                context.User,
                context.Request.Method,
                context.Request.Path.Value ?? string.Empty
            )
        )
        {
            context.Response.StatusCode = StatusCodes.Status403Forbidden;
            await context.Response.WriteAsJsonAsync(
                new { code = BlockedOfficeAccess.ErrorCode, message = BlockedOfficeAccess.ErrorMessage },
                context.RequestAborted
            );
            return;
        }

        await next(context);
    }
}
