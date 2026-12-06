using BuildingBlocks.Results;
using BuildingBlocks.Tenancy;
using BuildingBlocks.Web.Tenancy;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Abstractions;
using Microsoft.AspNetCore.Mvc.Filters;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace TaxVision.BuildingBlocks.Tests.Tenancy;

/// <summary>Rutas de plataforma con <c>{tenantId}</c>: solo oficinas de clientes que existen; lo demás, 404 igual.</summary>
public sealed class PlatformTenantRouteGuardTests
{
    private static readonly Guid Customer = Guid.Parse("5b0c2d4e-0000-0000-0000-000000000001");

    [Fact]
    public async Task Rejects_platform_tenant()
    {
        var (result, nextCalled) = await Run(PlatformTenant.Id.ToString(), knownTenants: [PlatformTenant.Id]);

        AssertNotFound(result);
        Assert.False(nextCalled);
    }

    [Fact]
    public async Task Rejects_unknown_tenant()
    {
        var (result, nextCalled) = await Run(Guid.NewGuid().ToString(), knownTenants: [Customer]);

        AssertNotFound(result);
        Assert.False(nextCalled);
    }

    [Fact]
    public async Task Allows_customer_tenant()
    {
        var (result, nextCalled) = await Run(Customer.ToString(), knownTenants: [Customer]);

        Assert.Null(result);
        Assert.True(nextCalled);
    }

    [Fact]
    public async Task Platform_and_unknown_answer_the_same()
    {
        var (platform, _) = await Run(PlatformTenant.Id.ToString(), knownTenants: [PlatformTenant.Id]);
        var (unknown, _) = await Run(Guid.NewGuid().ToString(), knownTenants: []);

        Assert.Equal(
            Assert.IsType<Error>(Assert.IsType<NotFoundObjectResult>(platform).Value),
            Assert.IsType<Error>(Assert.IsType<NotFoundObjectResult>(unknown).Value)
        );
    }

    [Fact]
    public async Task Rejects_empty_tenant()
    {
        var (result, nextCalled) = await Run(Guid.Empty.ToString(), knownTenants: [Guid.Empty]);

        AssertNotFound(result);
        Assert.False(nextCalled);
    }

    [Fact]
    public async Task Actions_without_the_route_key_pass_through()
    {
        var (result, nextCalled) = await Run(tenantRouteValue: null, knownTenants: []);

        Assert.Null(result);
        Assert.True(nextCalled);
    }

    private static void AssertNotFound(IActionResult? result)
    {
        var notFound = Assert.IsType<NotFoundObjectResult>(result);
        Assert.Equal(StatusCodes.Status404NotFound, notFound.StatusCode);
        Assert.Equal(PlatformTenantRouteGuardAttribute.ErrorCode, Assert.IsType<Error>(notFound.Value).Code);
    }

    private static async Task<(IActionResult? Result, bool NextCalled)> Run(
        string? tenantRouteValue,
        IReadOnlyCollection<Guid> knownTenants
    )
    {
        var services = new ServiceCollection()
            .AddSingleton<ITenantRouteDirectory>(new FakeDirectory(knownTenants))
            .BuildServiceProvider();
        var routeData = new RouteData();
        if (tenantRouteValue is not null)
            routeData.Values["tenantId"] = tenantRouteValue;

        var actionContext = new ActionContext(
            new DefaultHttpContext { RequestServices = services },
            routeData,
            new ActionDescriptor()
        );
        var executing = new ActionExecutingContext(actionContext, [], new Dictionary<string, object?>(), new object());
        var nextCalled = false;

        await new PlatformTenantRouteGuardAttribute().OnActionExecutionAsync(
            executing,
            () =>
            {
                nextCalled = true;
                return Task.FromResult(new ActionExecutedContext(actionContext, [], new object()));
            }
        );

        return (executing.Result, nextCalled);
    }

    private sealed class FakeDirectory(IReadOnlyCollection<Guid> known) : ITenantRouteDirectory
    {
        public Task<bool> ExistsAsync(Guid tenantId, CancellationToken ct = default) =>
            Task.FromResult(known.Contains(tenantId));
    }
}
