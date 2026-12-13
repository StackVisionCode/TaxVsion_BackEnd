using System.Net;
using System.Text.RegularExpressions;
using BuildingBlocks.Web.RateLimiting;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using TaxVision.Gateway.Middleware;
using Xunit;

namespace TaxVision.Gateway.Tests.Pipeline;

/// <summary>
/// V2-F9-L02 (OWASP API2/API9): la descarga directa del ZIP de la oficina desde el CRM es anónima (el token de un solo
/// uso es la credencial) y el Gateway la deja pasar con sus guardas reales; la superficie interna sigue cerrada; y el
/// propio Gateway solo publica salud y /platform/system (que exige token).
/// </summary>
public sealed class GatewayAnonymousSurfaceTests
{
    [Fact]
    public async Task Anonymous_office_files_download_reaches_cloud_storage()
    {
        await using var proxy = await Proxy.StartAsync();

        var response = await proxy.Client.GetAsync("/storage/exports/office-files/download/abc123-one-time-token");

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal(
            "/storage/exports/office-files/download/abc123-one-time-token",
            await response.Content.ReadAsStringAsync()
        );
    }

    // CP-08 (D-45): el ZIP cifrado con los identificadores fiscales también se baja directo con su enlace.
    [Fact]
    public async Task Anonymous_full_tax_id_download_reaches_customer()
    {
        await using var proxy = await Proxy.StartAsync();

        var response = await proxy.Client.GetAsync("/customers/exports/directory/abc123-token");

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal("/customers/exports/directory/abc123-token", await response.Content.ReadAsStringAsync());
    }

    [Theory]
    [InlineData("/storage/exports/office-files/download/abc123")]
    [InlineData("/customers/exports/directory/abc123")]
    public void Large_anonymous_downloads_skip_load_shedding(string path)
    {
        var prefixes = new ConfigurationBuilder()
            .AddJsonFile(Path.Combine(RepoRoot(), "src", "Gateway", "TaxVision.Gateway", "appsettings.json"))
            .Build()
            .GetSection("LoadShedding:PassThroughPathPrefixes")
            .Get<string[]>()!;

        Assert.Contains(prefixes, prefix => path.StartsWith(prefix, StringComparison.Ordinal));
    }

    [Theory]
    [InlineData("/storage/internal/files/x")]
    [InlineData("/internal/anything")]
    [InlineData("/auth/service-token")]
    public async Task Internal_surface_stays_closed_for_anonymous(string path)
    {
        await using var proxy = await Proxy.StartAsync();

        var response = await proxy.Client.GetAsync(path);

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
        Assert.Null(proxy.LastUpstreamPath);
    }

    [Fact]
    public void The_gateway_maps_only_health_platform_system_and_the_proxy()
    {
        var program = File.ReadAllText(Path.Combine(RepoRoot(), "src", "Gateway", "TaxVision.Gateway", "Program.cs"));

        var maps = Regex
            .Matches(program, @"app\.(Map\w*)\(\s*(""(?<path>[^""]*)"")?")
            .Select(m => m.Groups[1].Value + (m.Groups["path"].Success ? " " + m.Groups["path"].Value : ""))
            .Order(StringComparer.Ordinal)
            .ToArray();

        Assert.Equal(
            [
                "MapHealthChecks /health/dependencies",
                "MapHealthChecks /health/live",
                "MapHealthChecks /health/ready",
                "MapPlatformSystem",
                "MapReverseProxy",
            ],
            maps
        );
    }

    private static string RepoRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "TaxVision.slnx")))
            dir = dir.Parent;
        Assert.NotNull(dir);
        return dir!.FullName;
    }

    /// <summary>Gateway con las guardas que miran una petición anónima, el limitador y la ruta /storage real.</summary>
    private sealed class Proxy : IAsyncDisposable
    {
        private readonly WebApplication _upstream;
        private readonly WebApplication _gateway;
        private readonly string?[] _last;

        private Proxy(WebApplication upstream, WebApplication gateway, HttpClient client, string?[] last)
        {
            _upstream = upstream;
            _gateway = gateway;
            Client = client;
            _last = last;
        }

        public HttpClient Client { get; }

        public string? LastUpstreamPath => _last[0];

        public static async Task<Proxy> StartAsync()
        {
            var last = new string?[1];
            var upstream = Loopback(WebApplication.CreateBuilder());
            upstream.Map(
                "/{**path}",
                (HttpContext context) =>
                {
                    if (!context.Request.Path.StartsWithSegments("/health"))
                        last[0] = context.Request.Path.Value;
                    return Results.Text(context.Request.Path.Value);
                }
            );
            await upstream.StartAsync();

            var settings = GatewaySettings();
            var proxyConfig = new Dictionary<string, string?>
            {
                ["ReverseProxy:Clusters:cloudstorage:Destinations:cloudstorage1:Address"] = Address(upstream),
                ["ReverseProxy:Clusters:customer:Destinations:customer1:Address"] = Address(upstream),
                ["ReverseProxy:Clusters:auth:Destinations:auth1:Address"] = Address(upstream),
                [$"{ClosedTenantExportGuardOptions.SectionName}:Enabled"] = "true",
                [$"{PlatformRouteGuardOptions.SectionName}:Mode"] = "Reject",
            };
            foreach (var route in settings.GetSection("ReverseProxy:Routes").GetChildren())
            {
                if (route["ClusterId"] is not ("cloudstorage" or "auth" or "customer"))
                    continue;
                foreach (var (key, value) in route.AsEnumerable(makePathsRelative: true))
                    if (value is not null)
                        proxyConfig[$"ReverseProxy:Routes:{route.Key}:{key}"] = value;
            }

            var builder = WebApplication.CreateBuilder();
            builder.Configuration.AddInMemoryCollection(proxyConfig);
            builder.Services.AddReverseProxy().LoadFromConfig(builder.Configuration.GetSection("ReverseProxy"));
            builder.Services.Configure<ClosedTenantExportGuardOptions>(
                builder.Configuration.GetSection(ClosedTenantExportGuardOptions.SectionName)
            );
            builder.Services.Configure<PlatformRouteGuardOptions>(
                builder.Configuration.GetSection(PlatformRouteGuardOptions.SectionName)
            );
            builder.Services.AddTaxVisionGatewayRateLimiting(settings);
            var gateway = Loopback(builder);
            gateway.UseMiddleware<InternalSurfaceGuardMiddleware>();
            gateway.UseMiddleware<MfaEnrollmentGuardMiddleware>();
            gateway.UseMiddleware<OperatorAttestationGuardMiddleware>();
            gateway.UseMiddleware<ClosedTenantExportGuardMiddleware>();
            gateway.UseMiddleware<PlatformRouteGuardMiddleware>();
            gateway.UseRateLimiter();
            gateway.UseMiddleware<TenantPropagationMiddleware>();
            gateway.MapReverseProxy();
            await gateway.StartAsync();

            return new Proxy(upstream, gateway, new HttpClient { BaseAddress = new Uri(Address(gateway)) }, last);
        }

        public async ValueTask DisposeAsync()
        {
            Client.Dispose();
            await _gateway.DisposeAsync();
            await _upstream.DisposeAsync();
        }

        private static IConfiguration GatewaySettings()
        {
            return new ConfigurationBuilder()
                .AddJsonFile(Path.Combine(RepoRoot(), "src", "Gateway", "TaxVision.Gateway", "appsettings.json"))
                .Build();
        }

        private static WebApplication Loopback(WebApplicationBuilder builder)
        {
            builder.WebHost.UseUrls("http://127.0.0.1:0");
            builder.Logging.ClearProviders();
            return builder.Build();
        }

        private static string Address(WebApplication app) =>
            app.Services.GetRequiredService<IServer>().Features.Get<IServerAddressesFeature>()!.Addresses.First();
    }
}
