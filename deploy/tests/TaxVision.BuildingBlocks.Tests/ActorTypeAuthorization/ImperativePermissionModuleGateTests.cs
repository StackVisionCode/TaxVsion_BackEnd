using System.Security.Claims;
using BuildingBlocks.ActorTypeAuthorization;
using BuildingBlocks.RateLimiting;
using BuildingBlocks.Results;
using BuildingBlocks.Web.ActorTypeAuthorization;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace TaxVision.BuildingBlocks.Tests.ActorTypeAuthorization;

/// <summary>
/// La comprobación imperativa del permiso pasa por la misma decisión de módulo que <c>[HasPermission]</c>:
/// sin el módulo y con el escalón encendido, 403 con el código del gate; en log-only, deja pasar.
/// </summary>
[Collection(AuthorizationMetricsCollection.Name)]
public sealed class ImperativePermissionModuleGateTests
{
    [Fact]
    public async Task Enforced_module_missing_from_the_plan_denies_with_the_module_code()
    {
        var httpContext = Context(enabledModules: ["documents"], enforce: true, grant: true);

        var denial = await Assert.ThrowsAsync<ModuleUnavailableException>(() =>
            Source(grant: true).HasPermissionAndModuleAsync(httpContext, "connectors.accounts.write")
        );

        Assert.Equal("email", denial.Module);
        Assert.Equal("Authz.ModuleUnavailable", denial.Code);
    }

    [Fact]
    public async Task Log_only_lets_the_same_check_pass()
    {
        var httpContext = Context(enabledModules: ["documents"], enforce: false, grant: true);

        Assert.True(await Source(grant: true).HasPermissionAndModuleAsync(httpContext, "connectors.accounts.write"));
    }

    [Fact]
    public async Task Plan_with_the_module_passes_even_when_enforced()
    {
        var httpContext = Context(enabledModules: ["email"], enforce: true, grant: true);

        Assert.True(await Source(grant: true).HasPermissionAndModuleAsync(httpContext, "connectors.accounts.write"));
    }

    [Fact]
    public async Task Missing_permission_is_false_before_the_module_is_asked()
    {
        var httpContext = Context(enabledModules: ["documents"], enforce: true, grant: false);

        Assert.False(await Source(grant: false).HasPermissionAndModuleAsync(httpContext, "connectors.accounts.write"));
    }

    [Fact]
    public async Task Permission_without_module_is_never_gated()
    {
        var httpContext = Context(enabledModules: [], enforce: true, grant: true);

        Assert.True(await Source(grant: true).HasPermissionAndModuleAsync(httpContext, "users.manage"));
    }

    private static IUserPermissionsSource Source(bool grant) => new FixedPermissionsSource(grant);

    private static DefaultHttpContext Context(IReadOnlyList<string>? enabledModules, bool enforce, bool grant)
    {
        var settings = new Dictionary<string, string?>();
        if (enforce)
            settings[ModuleGateSettings.EnforceKey] = "true";

        var services = new ServiceCollection();
        services.AddSingleton<IConfiguration>(new ConfigurationBuilder().AddInMemoryCollection(settings).Build());
        services.AddSingleton<IUserPermissionsSource>(new FixedPermissionsSource(grant));
        services.AddSingleton<ITenantEntitlementModulesReader>(new FixedModulesReader(enabledModules));
        services.AddSingleton<ITenantModuleEntitlementsSource, TenantModuleEntitlementsSource>();
        services.AddSingleton<AuthorizationMetrics>();
        services.AddLogging();

        return new DefaultHttpContext
        {
            RequestServices = services.BuildServiceProvider(),
            User = new ClaimsPrincipal(
                new ClaimsIdentity(
                    [
                        new Claim("tenant_id", Guid.NewGuid().ToString()),
                        new Claim("actor_type", nameof(ActorType.TenantEmployee)),
                    ],
                    "Bearer"
                )
            ),
        };
    }

    private sealed class FixedPermissionsSource(bool allowed) : IUserPermissionsSource
    {
        public Task<bool> HasPermissionAsync(ClaimsPrincipal user, string permission, CancellationToken ct = default) =>
            Task.FromResult(allowed);
    }

    private sealed class FixedModulesReader(IReadOnlyList<string>? modules) : ITenantEntitlementModulesReader
    {
        public Task<IReadOnlyList<string>?> GetEnabledModulesAsync(Guid tenantId, CancellationToken ct = default) =>
            Task.FromResult(modules);
    }
}
