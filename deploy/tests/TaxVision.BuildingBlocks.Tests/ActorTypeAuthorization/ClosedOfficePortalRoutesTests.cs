using System.Security.Claims;
using BuildingBlocks.ActorTypeAuthorization;
using BuildingBlocks.Web.ActorTypeAuthorization;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Abstractions;
using Microsoft.AspNetCore.Mvc.Filters;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using Xunit;

namespace TaxVision.BuildingBlocks.Tests.ActorTypeAuthorization;

/// <summary>
/// CP-09 (D-91): barrera de cada servicio para el token de solo descarga del portal. Solo las acciones marcadas lo
/// aceptan y solo ahí se salta el gate de módulo. Sin la marca nada cambia.
/// </summary>
public sealed class ClosedOfficePortalRoutesTests
{
    [Fact]
    public void Marked_token_is_rejected_outside_portal_download_actions()
    {
        var context = FilterContext(DownloadOnly(), []);

        new ClosedOfficePortalFilter().OnAuthorization(context);

        var result = Assert.IsType<ObjectResult>(context.Result);
        Assert.Equal(StatusCodes.Status403Forbidden, result.StatusCode);
        Assert.Equal(
            ClosedOfficePortalAccess.ErrorCode,
            Assert.IsType<ProblemDetails>(result.Value).Extensions["code"]
        );
    }

    [Fact]
    public void Marked_token_reaches_portal_download_actions()
    {
        var context = FilterContext(DownloadOnly(), [new ClosedOfficePortalRouteAttribute()]);

        new ClosedOfficePortalFilter().OnAuthorization(context);

        Assert.Null(context.Result);
    }

    [Fact]
    public void The_mark_on_another_actor_is_still_rejected_outside_the_list()
    {
        var context = FilterContext(Marked("TenantAdmin"), []);

        new ClosedOfficePortalFilter().OnAuthorization(context);

        Assert.IsType<ObjectResult>(context.Result);
    }

    [Fact]
    public void A_full_session_is_not_affected()
    {
        var context = FilterContext(Client(), []);

        new ClosedOfficePortalFilter().OnAuthorization(context);

        Assert.Null(context.Result);
    }

    [Fact]
    public async Task Module_gate_is_skipped_only_on_portal_download_actions_with_the_mark()
    {
        var inner = new NoModules();

        Assert.True(await Check(inner, DownloadOnly(), [new ClosedOfficePortalRouteAttribute()]));
        Assert.False(await Check(inner, DownloadOnly(), []));
        Assert.False(await Check(inner, Client(), [new ClosedOfficePortalRouteAttribute()]));
        Assert.False(await Check(inner, Marked("TenantAdmin"), [new ClosedOfficePortalRouteAttribute()]));
    }

    [Fact]
    public void Registration_decorates_the_module_gate_and_adds_the_filter()
    {
        var services = new ServiceCollection();
        services.AddScoped<ITenantModuleEntitlementsSource, NoModules>();

        services.AddClosedOfficePortalAccess();

        using var provider = services.BuildServiceProvider();
        using var scope = provider.CreateScope();
        Assert.IsType<ClosedOfficePortalModuleSource>(
            scope.ServiceProvider.GetRequiredService<ITenantModuleEntitlementsSource>()
        );
        Assert.Contains(
            provider.GetRequiredService<IOptions<MvcOptions>>().Value.Filters,
            filter => filter is ClosedOfficePortalFilter
        );
    }

    [Fact]
    public void Registration_without_module_gate_fails_loudly()
    {
        var services = new ServiceCollection();

        Assert.Throws<InvalidOperationException>(() => services.AddClosedOfficePortalAccess());
    }

    private static Task<bool> Check(ITenantModuleEntitlementsSource inner, ClaimsPrincipal user, object[] metadata)
    {
        var http = new DefaultHttpContext { User = user };
        http.SetEndpoint(new Endpoint(null, new EndpointMetadataCollection(metadata), "test"));
        return new ClosedOfficePortalModuleSource(
            inner,
            new HttpContextAccessor { HttpContext = http }
        ).IsModuleEnabledAsync(user, "storage");
    }

    private static AuthorizationFilterContext FilterContext(ClaimsPrincipal user, object[] metadata) =>
        new(
            new ActionContext(
                new DefaultHttpContext { User = user },
                new RouteData(),
                new ActionDescriptor { EndpointMetadata = metadata }
            ),
            []
        );

    private static ClaimsPrincipal DownloadOnly() => Marked("CustomerPortal");

    private static ClaimsPrincipal Marked(string actorType) =>
        new(
            new ClaimsIdentity(
                [
                    new Claim("actor_type", actorType),
                    new Claim(ClosedOfficePortalAccess.ClaimType, ClosedOfficePortalAccess.DownloadOnly),
                ],
                "Bearer"
            )
        );

    private static ClaimsPrincipal Client() =>
        new(new ClaimsIdentity([new Claim("actor_type", "CustomerPortal")], "Bearer"));

    private sealed class NoModules : ITenantModuleEntitlementsSource
    {
        public Task<bool> IsModuleEnabledAsync(ClaimsPrincipal user, string module, CancellationToken ct = default) =>
            Task.FromResult(false);
    }
}
