using System.Reflection;
using System.Security.Claims;
using BuildingBlocks.ActorTypeAuthorization;
using BuildingBlocks.Web.ActorTypeAuthorization;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Abstractions;
using Microsoft.AspNetCore.Mvc.Filters;
using Microsoft.AspNetCore.Routing;
using TaxVision.CloudStorage.Api.Controllers;
using Xunit;

namespace TaxVision.CloudStorage.Tests.Api;

/// <summary>
/// CP-09 (D-91): segunda barrera del token de solo descarga del portal. CloudStorage solo lo acepta al listar y
/// descargar los archivos propios del cliente, aunque la oficina cerrada ya no tenga módulos.
/// </summary>
public sealed class CloudStoragePortalDownloadOnlyTests
{
    private static readonly MethodInfo List = Action<FilesController>(nameof(FilesController.List));
    private static readonly MethodInfo Upload = Action<FilesController>(nameof(FilesController.InitiateUpload));

    [Fact]
    public void Only_the_closed_list_accepts_the_mark() =>
        Assert.Equal(
            ClosedOfficePortalAccess.AllowedRoutes.Where(route => route.Path.StartsWith("/storage/")).Order(),
            ClosedOfficePortalRoutes.Declared(typeof(FilesController).Assembly).Order()
        );

    [Fact]
    public async Task Listing_and_downloading_work_without_modules()
    {
        var http = Http(List);

        Assert.True(
            await new ClosedOfficePortalModuleSource(new NoModules(), Accessor(http)).IsModuleEnabledAsync(
                http.User,
                "storage"
            )
        );
        Assert.Null(Authorize(http, List).Result);
    }

    [Fact]
    public async Task Uploading_is_rejected()
    {
        var http = Http(Upload);

        Assert.False(
            await new ClosedOfficePortalModuleSource(new NoModules(), Accessor(http)).IsModuleEnabledAsync(
                http.User,
                "storage"
            )
        );
        var result = Assert.IsType<ObjectResult>(Authorize(http, Upload).Result);
        Assert.Equal(StatusCodes.Status403Forbidden, result.StatusCode);
        Assert.Equal(
            ClosedOfficePortalAccess.ErrorCode,
            Assert.IsType<ProblemDetails>(result.Value).Extensions["code"]
        );
    }

    [Fact]
    public void Program_registers_the_portal_access() =>
        Assert.Contains(
            "AddClosedOfficePortalAccess(",
            File.ReadAllText(RepoFile("src", "Services", "CloudStorage", "TaxVision.CloudStorage.Api", "Program.cs")),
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
                        new Claim("actor_type", "CustomerPortal"),
                        new Claim(ClosedOfficePortalAccess.ClaimType, ClosedOfficePortalAccess.DownloadOnly),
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
        new ClosedOfficePortalFilter().OnAuthorization(context);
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
