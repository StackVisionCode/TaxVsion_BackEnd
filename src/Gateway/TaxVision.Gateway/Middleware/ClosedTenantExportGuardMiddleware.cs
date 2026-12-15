using BuildingBlocks.ActorTypeAuthorization;
using Microsoft.Extensions.Options;

namespace TaxVision.Gateway.Middleware;

/// <summary>Bandera del acceso de solo exportación (V2-F5-L12). Apagada por defecto.</summary>
public sealed class ClosedTenantExportGuardOptions
{
    public const string SectionName = "ClosedTenantExport";

    public bool Enabled { get; set; }
}

/// <summary>
/// Primera barrera del token de solo exportación de una oficina cerrada: fuera de la lista cerrada de
/// <see cref="ClosedTenantExportAccess"/> responde 403 <c>Tenant.ExportOnly</c>. Con la bandera apagada la marca no
/// abre nada. Cada servicio del inventario vuelve a comprobarlo (segunda barrera).
/// </summary>
public sealed class ClosedTenantExportGuardMiddleware(
    RequestDelegate next,
    IOptions<ClosedTenantExportGuardOptions> options
)
{
    public async Task InvokeAsync(HttpContext context)
    {
        if (!ClosedTenantExportAccess.IsExportOnly(context.User))
        {
            await next(context);
            return;
        }

        if (!Allowed(context.Request))
        {
            await DenyAsync(context, ClosedTenantExportAccess.ErrorCode, ClosedTenantExportAccess.ErrorMessage);
            return;
        }

        // Las descargas esperan la liberación de TaxOffix; pedirla y consultar la sesión, no.
        if (
            ClosedTenantExportAccess.IsExportRoute(context.Request.Method, context.Request.Path.Value ?? string.Empty)
            && !ClosedTenantExportAccess.IsExportReleased(context.User)
        )
        {
            await DenyAsync(
                context,
                ClosedTenantExportAccess.ReleaseRequiredCode,
                ClosedTenantExportAccess.ReleaseRequiredMessage
            );
            return;
        }

        await next(context);
    }

    private static Task DenyAsync(HttpContext context, string code, string message)
    {
        context.Response.StatusCode = StatusCodes.Status403Forbidden;
        return context.Response.WriteAsJsonAsync(new { code, message }, context.RequestAborted);
    }

    // La renovación es anónima (va por el refresh token); si el cliente adjunta el access token no debe cortarse.
    private bool Allowed(HttpRequest request) =>
        options.Value.Enabled
        && (
            ClosedTenantExportAccess.IsAllowed(request.Method, request.Path.Value ?? string.Empty)
            || (
                HttpMethods.IsPost(request.Method)
                && request.Path.Equals("/auth/refresh", StringComparison.OrdinalIgnoreCase)
            )
        );
}
