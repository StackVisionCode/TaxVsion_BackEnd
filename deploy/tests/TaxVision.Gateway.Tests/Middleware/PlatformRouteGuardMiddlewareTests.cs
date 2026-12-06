using System.Security.Claims;
using BuildingBlocks.ActorTypeAuthorization;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using TaxVision.Gateway.Middleware;
using Xunit;

namespace TaxVision.Gateway.Tests.Middleware;

/// <summary>
/// V2-F4-L02: las rutas de plataforma solo aceptan el token de la consola, el de servicio y, hasta F9, el de la app de
/// soporte. Las rutas de oficina bajo <c>admin</c> quedan como excepciones listadas.
/// </summary>
public sealed class PlatformRouteGuardMiddlewareTests
{
    private static async Task<(int Status, bool Passed, string Body)> SendAsync(
        string path,
        PlatformRouteGuardMode mode,
        params Claim[] claims
    )
    {
        var passed = false;
        var middleware = new PlatformRouteGuardMiddleware(
            _ =>
            {
                passed = true;
                return Task.CompletedTask;
            },
            new StaticOptions(new PlatformRouteGuardOptions { Mode = mode }),
            NullLogger<PlatformRouteGuardMiddleware>.Instance
        );
        var context = new DefaultHttpContext();
        context.Request.Path = path;
        context.Request.Method = "GET";
        context.Response.Body = new MemoryStream();
        context.User =
            claims.Length == 0
                ? new ClaimsPrincipal(new ClaimsIdentity())
                : new ClaimsPrincipal(new ClaimsIdentity(claims, "Bearer"));

        await middleware.InvokeAsync(context);
        context.Response.Body.Position = 0;
        return (context.Response.StatusCode, passed, await new StreamReader(context.Response.Body).ReadToEndAsync());
    }

    private static Claim[] Operator(string? sessionSurface, string app = "platform_console")
    {
        var claims = new List<Claim>
        {
            new(ClaimNames.ActorType, "PlatformAdmin"),
            new(AccessApplication.ClaimName, app),
        };
        if (sessionSurface is not null)
            claims.Add(new Claim(SessionSurfaceClaim.Type, sessionSurface));
        return [.. claims];
    }

    public static TheoryData<string> PlatformRoutes =>
        [
            "/auth/platform/operators",
            "/auth/admin/session-policy",
            "/billing/admin/redeclare-file-sources",
            "/calendar/platform/booking-pages",
            "/communication/admin/quota-policy",
            "/admin/subscription/plans",
            "/platform/settings",
            "/platform/branding/crm",
            "/growth/referrals/admin/codes",
            "/tasks/forms/platform/tenants",
            "/auth/onboarding/admin",
            "/auth/permissions/admin/users/0d1f6a9e-0f0a-4d7f-9a1e-2f2a0c1b7c11/reproject",
            "/AUTH/Platform/Audit",
        ];

    [Theory]
    [MemberData(nameof(PlatformRoutes))]
    public async Task Reject_mode_blocks_a_workspace_operator_token_on_platform_routes(string path)
    {
        var (status, passed, body) = await SendAsync(
            path,
            PlatformRouteGuardMode.Reject,
            Operator(SessionSurfaceClaim.Workspace)
        );

        Assert.False(passed);
        Assert.Equal(StatusCodes.Status403Forbidden, status);
        Assert.Contains(PlatformRouteGuardMiddleware.ErrorCode, body);
    }

    // Un token emitido antes del claim (CRM viejo) tampoco entra.
    [Fact]
    public async Task Reject_mode_blocks_an_operator_token_without_the_session_surface()
    {
        var (status, passed, _) = await SendAsync(
            "/auth/platform/operators",
            PlatformRouteGuardMode.Reject,
            Operator(null)
        );

        Assert.False(passed);
        Assert.Equal(StatusCodes.Status403Forbidden, status);
    }

    [Fact]
    public async Task Reject_mode_lets_the_console_token_in()
    {
        var (_, passed, _) = await SendAsync(
            "/admin/subscription/plans",
            PlatformRouteGuardMode.Reject,
            Operator(SessionSurfaceClaim.PlatformConsole)
        );

        Assert.True(passed);
    }

    // Hasta F9 la app de soporte sigue entrando: por el claim nuevo o, si es un token viejo, por su app.
    [Theory]
    [InlineData(SessionSurfaceClaim.SupportMobile, "platform_support")]
    [InlineData(null, "platform_support")]
    public async Task Reject_mode_lets_the_support_app_in_until_its_retirement(string? sessionSurface, string app)
    {
        var (_, passed, _) = await SendAsync(
            "/communication/admin/quota-policy",
            PlatformRouteGuardMode.Reject,
            Operator(sessionSurface, app)
        );

        Assert.True(passed);
    }

    [Fact]
    public async Task Reject_mode_lets_service_tokens_in()
    {
        var (_, passed, _) = await SendAsync(
            "/correspondence/admin/repair-cross-customer-threads",
            PlatformRouteGuardMode.Reject,
            new Claim(ClaimNames.ActorType, "Service")
        );

        Assert.True(passed);
    }

    // Las rutas de oficina bajo admin/ (TenantAdmin desde el Account) no son de plataforma.
    [Theory]
    [InlineData("/auth/admin/users/0d1f6a9e-0f0a-4d7f-9a1e-2f2a0c1b7c11/slot-priority")]
    [InlineData("/auth/admin/tenants/me/seat-slots")]
    public async Task Office_routes_under_admin_are_listed_exceptions(string path)
    {
        var (_, passed, _) = await SendAsync(
            path,
            PlatformRouteGuardMode.Reject,
            new Claim(ClaimNames.ActorType, "TenantAdmin"),
            new Claim(ClaimNames.Surface, AccessSurface.Account)
        );

        Assert.True(passed);
    }

    [Theory]
    [InlineData("/customers")]
    [InlineData("/auth/me")]
    [InlineData("/storage/settings/sharing")]
    [InlineData("/signature/settings/effective-limits")]
    [InlineData("/growth/referrals/programs/active")]
    public async Task Office_routes_are_not_affected(string path)
    {
        var (_, passed, _) = await SendAsync(
            path,
            PlatformRouteGuardMode.Reject,
            new Claim(ClaimNames.ActorType, "TenantEmployee")
        );

        Assert.True(passed);
    }

    // DMCA por oficina objetivo (V2-F8-L10): ruta admin, la cubre el patrón sin entrada propia.
    [Theory]
    [InlineData("POST", "/storage/admin/tenants/0d1f6a9e-0f0a-4d7f-9a1e-2f2a0c1b7c11/dmca-notices")]
    [InlineData(
        "POST",
        "/storage/admin/tenants/0d1f6a9e-0f0a-4d7f-9a1e-2f2a0c1b7c11/dmca-notices/0d1f6a9e-0f0a-4d7f-9a1e-2f2a0c1b7c11/reinstate"
    )]
    public void Dmca_notices_by_target_office_are_platform_routes(string method, string path) =>
        Assert.True(PlatformRouteGuardMiddleware.IsPlatformRoute(method, path));

    // Rutas solo de operador fuera del patrón admin/platform: con verbo cuando la ruta también sirve a la oficina.
    [Theory]
    [InlineData("GET", "/growth/codes")]
    [InlineData("POST", "/growth/codes/0d1f6a9e-0f0a-4d7f-9a1e-2f2a0c1b7c11/suspend")]
    [InlineData("POST", "/growth/referrals/programs")]
    [InlineData("GET", "/growth/referrals/programs")]
    [InlineData("GET", "/growth/referrals/programs/0d1f6a9e-0f0a-4d7f-9a1e-2f2a0c1b7c11")]
    [InlineData("POST", "/tenants")]
    [InlineData("PATCH", "/tenants/0d1f6a9e-0f0a-4d7f-9a1e-2f2a0c1b7c11/status")]
    [InlineData("POST", "/subscriptions/0d1f6a9e-0f0a-4d7f-9a1e-2f2a0c1b7c11/renew")]
    [InlineData("PUT", "/scribe/templates/invoice/dispatch-scope")]
    [InlineData("POST", "/wallet/pricing/publish")]
    [InlineData("POST", "/auth/onboarding/terms/publish")]
    public void Operator_only_routes_outside_the_pattern_are_platform_routes(string method, string path) =>
        Assert.True(PlatformRouteGuardMiddleware.IsPlatformRoute(method, path));

    [Theory]
    [InlineData("GET", "/growth/referrals/programs/active")]
    [InlineData("GET", "/tenants/current")]
    [InlineData("GET", "/subscriptions/me/status")]
    [InlineData("POST", "/scribe/templates/0d1f6a9e-0f0a-4d7f-9a1e-2f2a0c1b7c11/versions")]
    [InlineData("POST", "/storage/legal/dmca-notices/0d1f6a9e-0f0a-4d7f-9a1e-2f2a0c1b7c11/counter-notice")]
    [InlineData("GET", "/tasks/forms/library/w9")]
    [InlineData("GET", "/auth/onboarding/terms/current")]
    public void Shared_routes_next_to_them_stay_office_routes(string method, string path) =>
        Assert.False(PlatformRouteGuardMiddleware.IsPlatformRoute(method, path));

    // Sin token decide el servicio (login de consola, endpoints anónimos).
    [Fact]
    public async Task Anonymous_requests_reach_the_service()
    {
        var (_, passed, _) = await SendAsync("/auth/platform/console/login", PlatformRouteGuardMode.Reject);

        Assert.True(passed);
    }

    [Fact]
    public async Task Observe_mode_logs_and_lets_the_workspace_operator_through()
    {
        var (_, passed, _) = await SendAsync(
            "/auth/platform/operators",
            PlatformRouteGuardMode.Observe,
            Operator(SessionSurfaceClaim.Workspace)
        );

        Assert.True(passed);
    }

    [Fact]
    public async Task Allow_mode_changes_nothing()
    {
        var (_, passed, _) = await SendAsync(
            "/auth/platform/operators",
            PlatformRouteGuardMode.Allow,
            Operator(SessionSurfaceClaim.Workspace)
        );

        Assert.True(passed);
    }

    [Fact]
    public void The_shipped_configuration_starts_in_reject()
    {
        using var json = System.Text.Json.JsonDocument.Parse(File.ReadAllText(RepoFile("appsettings.json")));

        var mode = json.RootElement.GetProperty("Gateway").GetProperty("PlatformRoutes").GetProperty("Mode");

        Assert.Equal("Reject", mode.GetString());
    }

    private static string RepoFile(string name)
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "TaxVision.slnx")))
            dir = dir.Parent;
        Assert.NotNull(dir);
        return Path.Combine(dir!.FullName, "src", "Gateway", "TaxVision.Gateway", name);
    }

    private sealed class StaticOptions(PlatformRouteGuardOptions value) : IOptionsMonitor<PlatformRouteGuardOptions>
    {
        public PlatformRouteGuardOptions CurrentValue => value;

        public PlatformRouteGuardOptions Get(string? name) => value;

        public IDisposable? OnChange(Action<PlatformRouteGuardOptions, string?> listener) => null;
    }
}
