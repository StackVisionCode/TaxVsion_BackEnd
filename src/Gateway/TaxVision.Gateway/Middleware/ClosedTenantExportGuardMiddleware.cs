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
        if (ClosedTenantExportAccess.IsExportOnly(context.User) && !Allowed(context.Request))
        {
            context.Response.StatusCode = StatusCodes.Status403Forbidden;
            await context.Response.WriteAsJsonAsync(
                new { code = ClosedTenantExportAccess.ErrorCode, message = ClosedTenantExportAccess.ErrorMessage },
                context.RequestAborted
            );
            return;
        }

        await next(context);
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
