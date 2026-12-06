using System.Reflection;
using BuildingBlocks.ActorTypeAuthorization;
using BuildingBlocks.Tenancy;
using BuildingBlocks.Web.ActorTypeAuthorization;
using BuildingBlocks.Web.Tenancy;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Routing;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using TaxVision.Signature.Api.Controllers;
using TaxVision.Signature.Infrastructure;

namespace TaxVision.Signature.Tests.Api;

/// <summary>Barrido del Api: toda ruta solo-PlatformAdmin con <c>{tenantId}</c> lleva el guard de oficina.</summary>
public sealed class PlatformTenantRouteGuardCoverageTests
{
    [Fact]
    public void Every_platform_route_with_tenant_id_is_guarded()
    {
        var unguarded = PlatformTenantRoutes().Where(r => !r.Guarded).Select(r => r.Name).ToList();

        Assert.Empty(unguarded);
    }

    [Fact]
    public void The_sweep_finds_the_known_platform_routes()
    {
        var names = PlatformTenantRoutes().Select(r => r.Name).ToHashSet();

        Assert.Contains("SignatureAdminController.GetConstraints", names);
        Assert.Contains("SignatureAdminController.UpdateConstraints", names);
        // Rutas absolutas de la misma clase, sin oficina en la ruta.
        Assert.DoesNotContain("SignatureAdminController.ReassignSealedOwners", names);
    }

    [Fact]
    public void The_infrastructure_registers_the_route_directory()
    {
        var configuration = new ConfigurationBuilder()
            .AddInMemoryCollection(
                new Dictionary<string, string?>
                {
                    ["ConnectionStrings:Default"] = "Server=model-only;Database=model-only",
                }
            )
            .Build();
        var services = new ServiceCollection();

        services.AddSignatureInfrastructure(configuration);

        Assert.Contains(services, d => d.ServiceType == typeof(ITenantRouteDirectory));
    }

    private static IEnumerable<(string Name, bool Guarded)> PlatformTenantRoutes()
    {
        var controllers = typeof(SignatureAdminController)
            .Assembly.GetTypes()
            .Where(t => t is { IsClass: true, IsAbstract: false } && typeof(ControllerBase).IsAssignableFrom(t));

        foreach (var controller in controllers)
        {
            var prefixes = controller.GetCustomAttributes<RouteAttribute>().Select(r => r.Template).DefaultIfEmpty("");
            foreach (
                var action in controller.GetMethods(
                    BindingFlags.Public | BindingFlags.Instance | BindingFlags.DeclaredOnly
                )
            )
            {
                var templates = action
                    .GetCustomAttributes<HttpMethodAttribute>()
                    .SelectMany(h =>
                        prefixes.Select(p =>
                            h.Template is { } t && (t.StartsWith('/') || t.StartsWith("~/", StringComparison.Ordinal))
                                ? t
                                : $"{p}/{h.Template}"
                        )
                    );
                if (!templates.Any(t => t.Contains("{tenantId", StringComparison.Ordinal)))
                    continue;

                var actors = (
                    action.GetCustomAttribute<AllowActorTypesAttribute>()
                    ?? controller.GetCustomAttribute<AllowActorTypesAttribute>()
                )?.ActorTypes;
                if (actors is null || !actors.SequenceEqual([ActorType.PlatformAdmin]))
                    continue;

                var guarded =
                    action.GetCustomAttribute<PlatformTenantRouteGuardAttribute>() is not null
                    || controller.GetCustomAttribute<PlatformTenantRouteGuardAttribute>() is not null;
                yield return ($"{controller.Name}.{action.Name}", guarded);
            }
        }
    }
}
