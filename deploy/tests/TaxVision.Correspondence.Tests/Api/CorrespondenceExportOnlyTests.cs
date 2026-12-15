using System.Reflection;
using System.Security.Claims;
using BuildingBlocks.ActorTypeAuthorization;
using BuildingBlocks.Web.ActorTypeAuthorization;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Abstractions;
using Microsoft.AspNetCore.Mvc.Filters;
using Microsoft.AspNetCore.Routing;
using TaxVision.Correspondence.Api.Controllers;
using Xunit;

namespace TaxVision.Correspondence.Tests.Api;

/// <summary>Segunda barrera del acceso de solo exportación (V2-F5-L12): Correspondence solo lo acepta en la descarga de adjuntos.</summary>
public sealed class CorrespondenceExportOnlyTests
{
    private static readonly MethodInfo ExportAction = Action<MessagesController>("GetAttachmentDownloadUrl");
    private static readonly MethodInfo Other = Action<MessagesController>("GetBody");

    [Fact]
    public void Only_inventory_routes_accept_the_mark() =>
        Assert.Equal(
            ClosedTenantExportAccess.AllowedRoutes.Where(route => route.Path.StartsWith("/correspondence/")).Order(),
            ClosedTenantExportRoutes.Declared(typeof(MessagesController).Assembly).Order()
        );

    [Fact]
    public async Task Export_route_works_without_modules()
    {
        var http = Http(ExportAction);

        Assert.True(
            await new ClosedTenantExportModuleSource(new NoModules(), Accessor(http)).IsModuleEnabledAsync(
                http.User,
                "module"
            )
        );
        Assert.Null(Authorize(http, ExportAction).Result);
    }

    [Fact]
    public async Task Other_routes_are_rejected()
    {
        var http = Http(Other);

        Assert.False(
            await new ClosedTenantExportModuleSource(new NoModules(), Accessor(http)).IsModuleEnabledAsync(
                http.User,
                "module"
            )
        );
        var result = Assert.IsType<ObjectResult>(Authorize(http, Other).Result);
        Assert.Equal(StatusCodes.Status403Forbidden, result.StatusCode);
        Assert.Equal(
            ClosedTenantExportAccess.ErrorCode,
            Assert.IsType<ProblemDetails>(result.Value).Extensions["code"]
        );
    }

    [Fact]
    public void Program_registers_the_export_access() =>
        Assert.Contains(
            "AddClosedTenantExportAccess(",
            File.ReadAllText(
                RepoFile("src", "Services", "Correspondence", "TaxVision.Correspondence.Api", "Program.cs")
            ),
            StringComparison.Ordinal
        );

    private static MethodInfo Action<T>(string name) => typeof(T).GetMethods().First(method => method.Name == name);

    private static object[] Metadata(MethodInfo action) =>
        [.. action.DeclaringType!.GetCustomAttributes(true), .. action.GetCustomAttributes(true)];

    private static DefaultHttpContext Http(MethodInfo action)
    {
        var http = new DefaultHttpContext
        {
            User = new ClaimsPrincipal(
                new ClaimsIdentity(
                    [
                        new Claim("actor_type", "TenantAdmin"),
                        new Claim(ClosedTenantExportAccess.ClaimType, ClosedTenantExportAccess.ExportOnly),
                        new Claim(ClosedTenantExportAccess.ReleaseClaimType, ClosedTenantExportAccess.Released),
                    ],
                    "Bearer"
                )
            ),
        };
        http.SetEndpoint(new Endpoint(null, new EndpointMetadataCollection(Metadata(action)), action.Name));
        return http;
    }

    private static HttpContextAccessor Accessor(HttpContext http) => new() { HttpContext = http };

    private static AuthorizationFilterContext Authorize(HttpContext http, MethodInfo action)
    {
        var context = new AuthorizationFilterContext(
            new ActionContext(http, new RouteData(), new ActionDescriptor { EndpointMetadata = Metadata(action) }),
            []
        );
        new ClosedTenantExportFilter().OnAuthorization(context);
        return context;
    }

    private static string RepoFile(params string[] parts)
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "TaxVision.slnx")))
            dir = dir.Parent;
        Assert.NotNull(dir);
        return Path.Combine([dir!.FullName, .. parts]);
    }

    private sealed class NoModules : ITenantModuleEntitlementsSource
    {
        public Task<bool> IsModuleEnabledAsync(ClaimsPrincipal user, string module, CancellationToken ct = default) =>
            Task.FromResult(false);
    }
}
