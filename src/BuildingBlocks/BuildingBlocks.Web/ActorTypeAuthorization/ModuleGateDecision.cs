using System.Security.Claims;
using BuildingBlocks.Authorization;
using BuildingBlocks.Results;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace BuildingBlocks.Web.ActorTypeAuthorization;

/// <summary>
/// Decisión de módulo para un permiso ya concedido: la comparten <see cref="PermissionPolicyProvider"/> y la
/// comprobación imperativa (<see cref="ImperativeModuleGate"/>). Si el módulo no está en el plan, registra
/// (log-only) o lanza 403 <c>Authz.ModuleUnavailable</c> según el escalón de <see cref="ModuleGateSettings"/>.
/// Opt-in: sin <see cref="ITenantModuleEntitlementsSource"/> registrado no evalúa nada.
/// </summary>
internal static class ModuleGateDecision
{
    public static async Task ApplyAsync(
        HttpContext httpContext,
        ClaimsPrincipal user,
        string permission,
        AuthorizationMetrics? metrics
    )
    {
        var moduleSource = httpContext.RequestServices.GetService<ITenantModuleEntitlementsSource>();
        var module = PermissionModuleMap.ModuleFor(permission);
        if (moduleSource is null || module is null)
            return;

        var moduleEnabled = await moduleSource.IsModuleEnabledAsync(user, module, httpContext.RequestAborted);
        metrics?.RecordModuleDecision(moduleEnabled, module);
        if (moduleEnabled)
            return;

        // A6 — el escalón se decide POR MÓDULO, no por servicio: ver ModuleGateSettings. Un módulo fuera del
        // escalón sigue en log-only.
        var enforce = ModuleGateSettings.ShouldEnforce(
            httpContext.RequestServices.GetRequiredService<IConfiguration>(),
            module
        );
        if (enforce)
        {
            var denial = AuthorizationDenial.ForModule(module);
            denial.Record(httpContext);
            throw new ModuleUnavailableException(denial.Code, denial.Detail, module);
        }

        httpContext
            .RequestServices.GetRequiredService<ILoggerFactory>()
            .CreateLogger("BuildingBlocks.Web.ModuleGate")
            .LogInformation(
                "Module gate (log-only): permission {Permission} belongs to module {Module} "
                    + "which is NOT enabled for the tenant; would 403 once enforced.",
                permission,
                module
            );
    }
}
