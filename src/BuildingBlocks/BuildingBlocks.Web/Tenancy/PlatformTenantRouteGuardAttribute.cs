using BuildingBlocks.Results;
using BuildingBlocks.Tenancy;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Filters;
using Microsoft.Extensions.DependencyInjection;

namespace BuildingBlocks.Web.Tenancy;

/// <summary>
/// Rutas de plataforma con <c>{tenantId}</c>: solo pasan oficinas de clientes que existen. La oficina de plataforma
/// y una inexistente responden el mismo 404, sin revelar cuál existe. Corre después de la autorización, así que
/// quien no tiene permiso nunca llega aquí. Exige un <see cref="ITenantRouteDirectory"/> registrado en el servicio.
/// </summary>
[AttributeUsage(AttributeTargets.Class | AttributeTargets.Method, AllowMultiple = false)]
public sealed class PlatformTenantRouteGuardAttribute : Attribute, IAsyncActionFilter, IOrderedFilter
{
    public const string ErrorCode = "Tenant.NotFound";

    /// <summary>Nombre del valor de ruta con la oficina.</summary>
    public string RouteKey { get; init; } = "tenantId";

    // Antes de los demás filtros de acción: no se toca nada de una oficina que no pasa.
    public int Order { get; init; } = -1000;

    public async Task OnActionExecutionAsync(ActionExecutingContext context, ActionExecutionDelegate next)
    {
        // Acción de la clase sin la oficina en su ruta (ruta absoluta): nada que validar.
        if (!context.RouteData.Values.TryGetValue(RouteKey, out var raw) || raw is null)
        {
            await next();
            return;
        }

        if (
            !Guid.TryParse(raw.ToString(), out var tenantId)
            || tenantId == Guid.Empty
            || tenantId == PlatformTenant.Id
            || !await context
                .HttpContext.RequestServices.GetRequiredService<ITenantRouteDirectory>()
                .ExistsAsync(tenantId, context.HttpContext.RequestAborted)
        )
        {
            context.Result = new NotFoundObjectResult(new Error(ErrorCode, "Tenant not found."));
            return;
        }

        await next();
    }
}
