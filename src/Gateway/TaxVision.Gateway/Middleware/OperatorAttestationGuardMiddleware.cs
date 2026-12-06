using BuildingBlocks.ActorTypeAuthorization;

namespace TaxVision.Gateway.Middleware;

/// <summary>
/// Segunda capa del token «solo aviso» del operador (DV2-22): el gateway no lo deja salir de <c>/auth/</c>. Auth
/// decide qué endpoint acepta y los demás servicios lo rechazan por la audiencia; esto corta antes de llegar a ellos.
/// </summary>
public sealed class OperatorAttestationGuardMiddleware(RequestDelegate next)
{
    public async Task InvokeAsync(HttpContext context)
    {
        if (OperatorAttestationToken.IsRequired(context.User) && !context.Request.Path.StartsWithSegments("/auth"))
        {
            context.Response.StatusCode = StatusCodes.Status403Forbidden;
            await context.Response.WriteAsJsonAsync(
                new
                {
                    code = OperatorAttestationToken.ErrorCode,
                    message = "Sign the confidentiality notice to continue.",
                },
                context.RequestAborted
            );
            return;
        }

        await next(context);
    }
}
