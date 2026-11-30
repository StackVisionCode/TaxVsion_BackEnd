using BuildingBlocks.ActorTypeAuthorization;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Controllers;
using Microsoft.AspNetCore.Mvc.Filters;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace BuildingBlocks.Web.ActorTypeAuthorization;

/// <summary>
/// Control por aplicación (molde de <see cref="SurfaceAuthorizationFilter"/>): en las acciones con
/// <see cref="AllowApplicationsAttribute"/>, un token de otra aplicación se registra (<c>Measure</c>) o se deniega con
/// <c>Authz.ApplicationNotAllowed</c> (<c>Enforce</c>). Un token sin claim <c>app</c> pasa y se registra. Sin
/// <see cref="IApplicationAccessModeSource"/> registrado el modo es <c>Off</c>.
/// </summary>
public sealed class ApplicationAuthorizationFilter : IAsyncAuthorizationFilter
{
    private const string LoggerName = "BuildingBlocks.Web.Authorization";

    public async Task OnAuthorizationAsync(AuthorizationFilterContext context)
    {
        if (context.ActionDescriptor is not ControllerActionDescriptor descriptor)
            return;
        var declared = Declared(descriptor);
        if (declared is null || IsSkipped(descriptor))
            return;

        var http = context.HttpContext;
        var source = http.RequestServices?.GetService<IApplicationAccessModeSource>();
        if (source is null)
            return;
        var mode = await source.GetModeAsync(http.RequestAborted);
        if (mode == ApplicationAccessMode.Off)
            return;

        var app = http.User.FindFirst(AccessApplication.ClaimName)?.Value;
        if (string.IsNullOrWhiteSpace(app))
        {
            LogMissingClaim(http);
            return;
        }
        if (declared.Applications.Contains(app, StringComparer.Ordinal))
            return;

        if (mode == ApplicationAccessMode.Measure)
        {
            LogWouldDeny(http, app);
            return;
        }
        context.Result = new ObjectResult(AuthorizationDenial.ApplicationNotAllowed.ToProblemDetails(http))
        {
            StatusCode = StatusCodes.Status403Forbidden,
            ContentTypes = { "application/problem+json" },
        };
    }

    // El atributo del método gana al del controller.
    private static AllowApplicationsAttribute? Declared(ControllerActionDescriptor descriptor) =>
        descriptor.MethodInfo.GetCustomAttributes(inherit: true).OfType<AllowApplicationsAttribute>().FirstOrDefault()
        ?? descriptor
            .ControllerTypeInfo.GetCustomAttributes(inherit: true)
            .OfType<AllowApplicationsAttribute>()
            .FirstOrDefault();

    private static bool IsSkipped(ControllerActionDescriptor descriptor) =>
        HasAttribute<AllowAnonymousAttribute>(descriptor)
        || HasAttribute<AuthorizedByCapabilityTokenAttribute>(descriptor);

    private static bool HasAttribute<T>(ControllerActionDescriptor descriptor)
        where T : Attribute =>
        descriptor.MethodInfo.GetCustomAttributes(typeof(T), inherit: true).Length > 0
        || descriptor.ControllerTypeInfo.GetCustomAttributes(typeof(T), inherit: true).Length > 0;

    private static ILogger? Logger(HttpContext http) =>
        http.RequestServices?.GetService<ILoggerFactory>()?.CreateLogger(LoggerName);

    private static void LogMissingClaim(HttpContext http) =>
        Logger(http)
            ?.LogInformation(
                "Token without the app claim on {Method} {Path}; let through.",
                http.Request.Method,
                http.Request.Path.Value
            );

    private static void LogWouldDeny(HttpContext http, string app) =>
        Logger(http)
            ?.LogInformation(
                "Application {App} would deny on {Method} {Path} (Measure); let through.",
                app,
                http.Request.Method,
                http.Request.Path.Value
            );
}
