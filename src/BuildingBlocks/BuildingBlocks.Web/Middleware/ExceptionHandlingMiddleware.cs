using BuildingBlocks.Results;
using BuildingBlocks.Web.ActorTypeAuthorization;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Logging;

namespace BuildingBlocks.Web.Middleware;

public sealed class ExceptionHandlingMiddleware(RequestDelegate next, ILogger<ExceptionHandlingMiddleware> logger)
{
    public async Task InvokeAsync(HttpContext ctx)
    {
        try
        {
            await next(ctx);
        }
        catch (Exception ex)
        {
            logger.LogError(
                ex,
                "An unhandled exception occurred while processing the request in {Path}",
                ctx.Request.Path
            );

            // H-18 — si la respuesta ya empezó a escribirse (streaming, o un handler que ya mandó
            // bytes), tocar StatusCode o el body lanza y enmascara la excepción original. Mismo
            // criterio que el ExceptionHandlerMiddleware de ASP.NET Core: relanzar para que el host
            // corte la conexión y el cliente vea una respuesta truncada, no una a medias.
            if (ctx.Response.HasStarted)
                throw;

            var (status, title, detail, code) = ex switch
            {
                ConflictException conflict => (
                    StatusCodes.Status409Conflict,
                    "Conflict",
                    conflict.Message,
                    conflict.Code
                ),
                // RBAC Fase 7 — ProjectionPermissionsSource lanza esto cuando el perm_v del JWT
                // quedó atrás de la proyección local: el frontend debe refrescar el token y
                // reintentar, no es un error del servidor.
                UnauthorizedAccessException staleToken => (
                    StatusCodes.Status401Unauthorized,
                    "Unauthorized",
                    "Your session's permissions are out of date. Refresh your token and try again.",
                    staleToken.Message
                ),
                // Gate de módulo en enforce — el plan del tenant no incluye el módulo del permiso.
                ModuleUnavailableException moduleUnavailable => (
                    StatusCodes.Status403Forbidden,
                    "Forbidden",
                    moduleUnavailable.Message,
                    moduleUnavailable.Code
                ),
                _ => (
                    StatusCodes.Status500InternalServerError,
                    "Internal Server Error",
                    "An unexpected error occurred while processing your request. Use the Correlation ID to report the issue.",
                    "Server.Unexpected"
                ),
            };

            ctx.Response.StatusCode = status;
            var problem = new ProblemDetails
            {
                Status = status,
                Title = title,
                Detail = detail,
                Extensions =
                {
                    ["code"] = code,
                    ["correlationId"] =
                        ctx.Response.Headers[CorrelationIdMiddleware.Header].FirstOrDefault()
                        ?? ctx.Request.Headers[CorrelationIdMiddleware.Header].FirstOrDefault(),
                },
            };

            // A5 — el 403 del gate de módulo cierra el mismo contrato que las capas 1 y 2: `reason` para
            // que el frontend elija la pantalla, y `module` para poder nombrarlo sin mantener su propia
            // copia del mapa permiso → módulo.
            if (ex is ModuleUnavailableException moduleDenied)
            {
                problem.Extensions["reason"] = AuthorizationDenialReasons.Module;
                if (moduleDenied.Module is not null)
                    problem.Extensions["module"] = moduleDenied.Module;
            }

            if (ex is ConflictException { Params: not null } withParams)
                problem.Extensions["params"] = withParams.Params;

            await ctx.Response.WriteAsJsonAsync(problem);
        }
    }
}
