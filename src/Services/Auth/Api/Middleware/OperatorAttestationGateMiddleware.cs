using BuildingBlocks.ActorTypeAuthorization;
using Microsoft.AspNetCore.Authorization;
using TaxVision.Auth.Api.Common;

namespace TaxVision.Auth.Api.Middleware;

/// <summary>
/// Un token «solo aviso» (el operador no firmó la versión vigente, DV2-22) sirve únicamente para leer el aviso,
/// firmarlo o cerrar sesión (<see cref="OperatorAttestationToken.AllowedRoutes"/>) y para los endpoints anónimos
/// (login, refresh). Cualquier otro responde 403 <c>Attestation.Required</c>. Corre justo después de la autenticación.
/// </summary>
public sealed class OperatorAttestationGateMiddleware(RequestDelegate next)
{
    public async Task InvokeAsync(HttpContext context)
    {
        if (
            !OperatorAttestationToken.IsRequired(context.User)
            || OperatorAttestationToken.IsAllowed(context.Request.Method, context.Request.Path)
            || PlatformConsoleRoutes.IsLogout(context.Request.Method, context.Request.Path)
            || context.GetEndpoint()?.Metadata.GetMetadata<IAllowAnonymous>() is not null
        )
        {
            await next(context);
            return;
        }

        context.Response.StatusCode = StatusCodes.Status403Forbidden;
        await context.Response.WriteAsJsonAsync(
            new { code = OperatorAttestationToken.ErrorCode, message = "Sign the confidentiality notice to continue." },
            context.RequestAborted
        );
    }
}
