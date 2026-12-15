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
/// Barrera de cada servicio para el token de solo exportación (V2-F5-L12): solo las acciones marcadas lo aceptan y
/// solo ahí se salta el gate de módulo. Sin la marca nada cambia.
/// </summary>
public sealed class ClosedTenantExportRoutesTests
{
    [Fact]
    public void Marked_token_is_rejected_outside_export_actions()
    {
        var context = FilterContext(ExportOnly(), []);

        new ClosedTenantExportFilter().OnAuthorization(context);

        var result = Assert.IsType<ObjectResult>(context.Result);
        Assert.Equal(StatusCodes.Status403Forbidden, result.StatusCode);
        Assert.Equal(
            ClosedTenantExportAccess.ErrorCode,
            Assert.IsType<ProblemDetails>(result.Value).Extensions["code"]
        );
    }

    [Fact]
    public void Marked_token_reaches_export_actions()
    {
        var context = FilterContext(ExportOnly(), [new ClosedTenantExportRouteAttribute()]);

        new ClosedTenantExportFilter().OnAuthorization(context);

        Assert.Null(context.Result);
    }

    [Fact]
    public async Task Without_the_release_the_marked_token_downloads_nothing()
    {
        var context = FilterContext(ExportOnly(released: false), [new ClosedTenantExportRouteAttribute()]);

        new ClosedTenantExportFilter().OnAuthorization(context);

        var result = Assert.IsType<ObjectResult>(context.Result);
        Assert.Equal(StatusCodes.Status403Forbidden, result.StatusCode);
        Assert.Equal(
            ClosedTenantExportAccess.ReleaseRequiredCode,
            Assert.IsType<ProblemDetails>(result.Value).Extensions["code"]
        );
        Assert.False(
            await Source(new NoModules(), ExportOnly(released: false), [new ClosedTenantExportRouteAttribute()]).Check()
        );
    }

    [Fact]
    public void A_full_session_is_not_affected()
    {
        var context = FilterContext(Staff(), []);

        new ClosedTenantExportFilter().OnAuthorization(context);

        Assert.Null(context.Result);
    }

    [Fact]
    public async Task Module_gate_is_skipped_only_on_export_actions_with_the_mark()
    {
        var inner = new NoModules();

        Assert.True(await Source(inner, ExportOnly(), [new ClosedTenantExportRouteAttribute()]).Check());
        Assert.False(await Source(inner, ExportOnly(), []).Check());
        Assert.False(await Source(inner, Staff(), [new ClosedTenantExportRouteAttribute()]).Check());
    }

    // CP-03 (D-12): oficina bloqueada por impago en su ventana de cierre; el token es normal y lleva la marca.
    [Fact]
    public async Task Blocked_office_admin_skips_the_module_gate_only_on_export_actions()
    {
        var inner = new NoModules();

        Assert.True(await Source(inner, BlockedOfficeAdmin(), [new ClosedTenantExportRouteAttribute()]).Check());
        Assert.False(await Source(inner, BlockedOfficeAdmin(), []).Check());
        Assert.False(await Source(inner, BlockedOfficeStaff(), [new ClosedTenantExportRouteAttribute()]).Check());
    }

    [Fact]
    public void Blocked_office_admin_keeps_the_rest_of_the_workspace()
    {
        var context = FilterContext(BlockedOfficeAdmin(), []);

        new ClosedTenantExportFilter().OnAuthorization(context);

        Assert.Null(context.Result);
    }

    [Fact]
    public void Registration_decorates_the_module_gate_and_adds_the_filter()
    {
        var services = new ServiceCollection();
        services.AddScoped<ITenantModuleEntitlementsSource, NoModules>();

        services.AddClosedTenantExportAccess();

        using var provider = services.BuildServiceProvider();
        using var scope = provider.CreateScope();
        Assert.IsType<ClosedTenantExportModuleSource>(
            scope.ServiceProvider.GetRequiredService<ITenantModuleEntitlementsSource>()
        );
        Assert.Contains(
            provider.GetRequiredService<IOptions<MvcOptions>>().Value.Filters,
            filter => filter is ClosedTenantExportFilter
        );
    }

    [Fact]
    public void Registration_without_module_gate_fails_loudly()
    {
        var services = new ServiceCollection();

        Assert.Throws<InvalidOperationException>(() => services.AddClosedTenantExportAccess());
    }

    private static (ClosedTenantExportModuleSource Source, ClaimsPrincipal User) Source(
        ITenantModuleEntitlementsSource inner,
        ClaimsPrincipal user,
        object[] metadata
    )
    {
        var http = new DefaultHttpContext { User = user };
        http.SetEndpoint(new Endpoint(null, new EndpointMetadataCollection(metadata), "test"));
        return (new ClosedTenantExportModuleSource(inner, new HttpContextAccessor { HttpContext = http }), user);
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

    private static ClaimsPrincipal ExportOnly(bool released = true)
    {
        List<Claim> claims =
        [
            new("actor_type", "TenantAdmin"),
            new(ClosedTenantExportAccess.ClaimType, ClosedTenantExportAccess.ExportOnly),
        ];
        if (released)
            claims.Add(new Claim(ClosedTenantExportAccess.ReleaseClaimType, ClosedTenantExportAccess.Released));
        return new ClaimsPrincipal(new ClaimsIdentity(claims, "Bearer"));
    }

    private static ClaimsPrincipal BlockedOfficeAdmin() =>
        new(
            new ClaimsIdentity(
                [
                    new Claim("actor_type", "TenantAdmin"),
                    new Claim(ClosedTenantExportAccess.BlockedOfficeClaimType, ClosedTenantExportAccess.BlockedOffice),
                ],
                "Bearer"
            )
        );

    // La marca en un token que no es del TenantAdmin no abre nada.
    private static ClaimsPrincipal BlockedOfficeStaff() =>
        new(
            new ClaimsIdentity(
                [
                    new Claim("actor_type", "TenantEmployee"),
                    new Claim(ClosedTenantExportAccess.BlockedOfficeClaimType, ClosedTenantExportAccess.BlockedOffice),
                ],
                "Bearer"
            )
        );

    private static ClaimsPrincipal Staff() =>
        new(new ClaimsIdentity([new Claim("actor_type", "TenantAdmin")], "Bearer"));

    private sealed class NoModules : ITenantModuleEntitlementsSource
    {
        public Task<bool> IsModuleEnabledAsync(ClaimsPrincipal user, string module, CancellationToken ct = default) =>
            Task.FromResult(false);
    }
}

internal static class ClosedTenantExportSourceCheck
{
    public static Task<bool> Check(this (ClosedTenantExportModuleSource Source, ClaimsPrincipal User) pair) =>
        pair.Source.IsModuleEnabledAsync(pair.User, "storage");
}
