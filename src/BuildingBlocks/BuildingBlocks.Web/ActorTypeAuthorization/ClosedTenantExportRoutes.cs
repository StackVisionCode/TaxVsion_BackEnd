using System.Reflection;
using System.Security.Claims;
using BuildingBlocks.ActorTypeAuthorization;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Filters;
using Microsoft.AspNetCore.Mvc.Routing;
using Microsoft.Extensions.DependencyInjection;

namespace BuildingBlocks.Web.ActorTypeAuthorization;

/// <summary>
/// Acción de exportación que acepta el token de solo exportación de una oficina cerrada (V2-F5-L12). Solo las rutas
/// del inventario de <see cref="ClosedTenantExportAccess"/> la llevan.
/// </summary>
[AttributeUsage(AttributeTargets.Method)]
public sealed class ClosedTenantExportRouteAttribute : Attribute;

/// <summary>Reglas de la segunda barrera del token de solo exportación, compartidas por el filtro y el gate de módulo.</summary>
public static class ClosedTenantExportRoutes
{
    /// <summary>
    /// ¿La petición trae una exportación liberada (oficina cerrada o, CP-03, bloqueada en su plazo de cierre) y su
    /// acción es de exportación?
    /// </summary>
    public static bool IsExportRequest(ClaimsPrincipal user, IEnumerable<object>? endpointMetadata) =>
        (ClosedTenantExportAccess.IsExportOnly(user) || ClosedTenantExportAccess.IsBlockedOfficeExport(user))
        && ClosedTenantExportAccess.IsExportReleased(user)
        && IsExportAction(endpointMetadata);

    public static bool IsExportAction(IEnumerable<object>? endpointMetadata) =>
        endpointMetadata?.OfType<ClosedTenantExportRouteAttribute>().Any() == true;

    /// <summary>Rutas (método y plantilla sin restricciones) de las acciones marcadas en un ensamblado de Api.</summary>
    public static IReadOnlyList<(string Method, string Path)> Declared(Assembly apiAssembly) =>
        [
            .. apiAssembly
                .GetTypes()
                .Where(type => typeof(ControllerBase).IsAssignableFrom(type) && !type.IsAbstract)
                .SelectMany(type =>
                    type.GetMethods(BindingFlags.Public | BindingFlags.Instance)
                        .Where(method => method.IsDefined(typeof(ClosedTenantExportRouteAttribute), true))
                        .SelectMany(method =>
                            method
                                .GetCustomAttributes<HttpMethodAttribute>()
                                .SelectMany(http =>
                                    http.HttpMethods.Select(verb =>
                                        (
                                            verb.ToUpperInvariant(),
                                            RoutePath(
                                                type.GetCustomAttribute<RouteAttribute>()?.Template,
                                                http.Template
                                            )
                                        )
                                    )
                                )
                        )
                ),
        ];

    // "storage/files" + "{fileId:guid}/download-url" → "/storage/files/{fileId}/download-url".
    private static string RoutePath(string? prefix, string? template)
    {
        var full =
            string.IsNullOrEmpty(template) ? prefix ?? string.Empty
            : template.StartsWith('/') || template.StartsWith("~/", StringComparison.Ordinal)
                ? template.TrimStart('~', '/')
            : $"{prefix}/{template}";
        var segments = full.Trim('/')
            .Split('/')
            .Select(segment =>
                segment.StartsWith('{') && segment.Contains(':') ? segment[..segment.IndexOf(':')] + "}" : segment
            );
        return "/" + string.Join('/', segments);
    }
}

/// <summary>
/// Filtro global: con la marca de solo exportación, toda acción que no sea de exportación responde 403
/// <c>Tenant.ExportOnly</c>, y la de exportación sin liberar, <c>Tenant.ExportReleaseRequired</c>. Sin la marca no hace
/// nada.
/// </summary>
public sealed class ClosedTenantExportFilter : IAuthorizationFilter
{
    private static readonly AuthorizationDenial Denial = new(
        ClosedTenantExportAccess.ErrorCode,
        "tenant_access",
        ClosedTenantExportAccess.ErrorMessage
    );

    private static readonly AuthorizationDenial ReleaseDenial = new(
        ClosedTenantExportAccess.ReleaseRequiredCode,
        ClosedTenantExportAccess.ReleaseClaimType,
        ClosedTenantExportAccess.ReleaseRequiredMessage
    );

    public void OnAuthorization(AuthorizationFilterContext context)
    {
        if (!ClosedTenantExportAccess.IsExportOnly(context.HttpContext.User))
            return;
        var isExport = ClosedTenantExportRoutes.IsExportAction(context.ActionDescriptor.EndpointMetadata);
        if (isExport && ClosedTenantExportAccess.IsExportReleased(context.HttpContext.User))
            return;

        context.Result = new ObjectResult((isExport ? ReleaseDenial : Denial).ToProblemDetails(context.HttpContext))
        {
            StatusCode = StatusCodes.Status403Forbidden,
            ContentTypes = { "application/problem+json" },
        };
    }
}

/// <summary>
/// Excepción explícita al gate de módulo: una oficina cerrada ya no tiene módulos, pero su TenantAdmin con la marca
/// puede usar las acciones de exportación (igual el de una oficina bloqueada por impago, CP-03). En cualquier otra ruta,
/// o sin la marca, decide la fuente de siempre.
/// </summary>
public sealed class ClosedTenantExportModuleSource(ITenantModuleEntitlementsSource inner, IHttpContextAccessor accessor)
    : ITenantModuleEntitlementsSource
{
    public Task<bool> IsModuleEnabledAsync(ClaimsPrincipal user, string module, CancellationToken ct = default) =>
        accessor.HttpContext is { } http && ClosedTenantExportRoutes.IsExportRequest(user, http.GetEndpoint()?.Metadata)
            ? Task.FromResult(true)
            : inner.IsModuleEnabledAsync(user, module, ct);
}

public static class ClosedTenantExportRegistration
{
    /// <summary>
    /// Alta de la segunda barrera en un servicio del inventario. Va después de <c>AddModuleGate</c>: decora su
    /// fuente y agrega el filtro global. Sin gate de módulo registrado falla al arrancar.
    /// </summary>
    public static IServiceCollection AddClosedTenantExportAccess(this IServiceCollection services)
    {
        var gate =
            services.LastOrDefault(descriptor => descriptor.ServiceType == typeof(ITenantModuleEntitlementsSource))
            ?? throw new InvalidOperationException(
                "AddClosedTenantExportAccess needs the module gate: call AddModuleGate first."
            );

        services.AddHttpContextAccessor();
        services.Remove(gate);
        services.Add(
            ServiceDescriptor.Describe(
                typeof(ITenantModuleEntitlementsSource),
                provider => new ClosedTenantExportModuleSource(
                    Inner(provider, gate),
                    provider.GetRequiredService<IHttpContextAccessor>()
                ),
                gate.Lifetime
            )
        );
        services.Configure<MvcOptions>(options => options.Filters.Add(new ClosedTenantExportFilter()));
        return services;
    }

    private static ITenantModuleEntitlementsSource Inner(IServiceProvider provider, ServiceDescriptor gate) =>
        (ITenantModuleEntitlementsSource)(
            gate.ImplementationInstance
            ?? gate.ImplementationFactory?.Invoke(provider)
            ?? ActivatorUtilities.CreateInstance(provider, gate.ImplementationType!)
        );
}
