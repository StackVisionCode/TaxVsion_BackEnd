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
/// CP-09 (D-91): acción que acepta el token de solo descarga del portal de una oficina cerrada. Solo las rutas de
/// <see cref="ClosedOfficePortalAccess.AllowedRoutes"/> la llevan.
/// </summary>
[AttributeUsage(AttributeTargets.Method)]
public sealed class ClosedOfficePortalRouteAttribute : Attribute;

/// <summary>Reglas de la segunda barrera del token de solo descarga del portal.</summary>
public static class ClosedOfficePortalRoutes
{
    /// <summary>¿Cliente del portal con la marca y acción de descarga?</summary>
    public static bool IsPortalDownloadRequest(ClaimsPrincipal user, IEnumerable<object>? endpointMetadata) =>
        ClosedOfficePortalAccess.IsDownloadOnly(user) && IsPortalDownloadAction(endpointMetadata);

    public static bool IsPortalDownloadAction(IEnumerable<object>? endpointMetadata) =>
        endpointMetadata?.OfType<ClosedOfficePortalRouteAttribute>().Any() == true;

    /// <summary>Rutas (método y plantilla sin restricciones) de las acciones marcadas en un ensamblado de Api.</summary>
    public static IReadOnlyList<(string Method, string Path)> Declared(Assembly apiAssembly) =>
        [
            .. apiAssembly
                .GetTypes()
                .Where(type => typeof(ControllerBase).IsAssignableFrom(type) && !type.IsAbstract)
                .SelectMany(type =>
                    type.GetMethods(BindingFlags.Public | BindingFlags.Instance)
                        .Where(method => method.IsDefined(typeof(ClosedOfficePortalRouteAttribute), true))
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
/// Filtro global: con la marca de solo descarga, toda acción que no sea de descarga del portal responde 403
/// <c>Tenant.PortalDownloadOnly</c>. Sin la marca no hace nada.
/// </summary>
public sealed class ClosedOfficePortalFilter : IAuthorizationFilter
{
    private static readonly AuthorizationDenial Denial = new(
        ClosedOfficePortalAccess.ErrorCode,
        ClosedOfficePortalAccess.ClaimType,
        ClosedOfficePortalAccess.ErrorMessage
    );

    public void OnAuthorization(AuthorizationFilterContext context)
    {
        if (!ClosedOfficePortalAccess.HasMark(context.HttpContext.User))
            return;
        if (
            ClosedOfficePortalAccess.IsDownloadOnly(context.HttpContext.User)
            && ClosedOfficePortalRoutes.IsPortalDownloadAction(context.ActionDescriptor.EndpointMetadata)
        )
            return;

        context.Result = new ObjectResult(Denial.ToProblemDetails(context.HttpContext))
        {
            StatusCode = StatusCodes.Status403Forbidden,
            ContentTypes = { "application/problem+json" },
        };
    }
}

/// <summary>
/// Excepción explícita al gate de módulo: una oficina cerrada ya no tiene módulos, pero su cliente con la marca puede
/// usar las acciones de descarga del portal. En cualquier otra ruta, o sin la marca, decide la fuente de siempre.
/// </summary>
public sealed class ClosedOfficePortalModuleSource(ITenantModuleEntitlementsSource inner, IHttpContextAccessor accessor)
    : ITenantModuleEntitlementsSource
{
    public Task<bool> IsModuleEnabledAsync(ClaimsPrincipal user, string module, CancellationToken ct = default) =>
        accessor.HttpContext is { } http
        && ClosedOfficePortalRoutes.IsPortalDownloadRequest(user, http.GetEndpoint()?.Metadata)
            ? Task.FromResult(true)
            : inner.IsModuleEnabledAsync(user, module, ct);
}

public static class ClosedOfficePortalRegistration
{
    /// <summary>
    /// Alta de la segunda barrera en un servicio con descargas del portal. Va después de <c>AddModuleGate</c>: decora su
    /// fuente y agrega el filtro global. Sin gate de módulo registrado falla al arrancar.
    /// </summary>
    public static IServiceCollection AddClosedOfficePortalAccess(this IServiceCollection services)
    {
        var gate =
            services.LastOrDefault(descriptor => descriptor.ServiceType == typeof(ITenantModuleEntitlementsSource))
            ?? throw new InvalidOperationException(
                "AddClosedOfficePortalAccess needs the module gate: call AddModuleGate first."
            );

        services.AddHttpContextAccessor();
        services.Remove(gate);
        services.Add(
            ServiceDescriptor.Describe(
                typeof(ITenantModuleEntitlementsSource),
                provider => new ClosedOfficePortalModuleSource(
                    Inner(provider, gate),
                    provider.GetRequiredService<IHttpContextAccessor>()
                ),
                gate.Lifetime
            )
        );
        services.Configure<MvcOptions>(options => options.Filters.Add(new ClosedOfficePortalFilter()));
        return services;
    }

    private static ITenantModuleEntitlementsSource Inner(IServiceProvider provider, ServiceDescriptor gate) =>
        (ITenantModuleEntitlementsSource)(
            gate.ImplementationInstance
            ?? gate.ImplementationFactory?.Invoke(provider)
            ?? ActivatorUtilities.CreateInstance(provider, gate.ImplementationType!)
        );
}
