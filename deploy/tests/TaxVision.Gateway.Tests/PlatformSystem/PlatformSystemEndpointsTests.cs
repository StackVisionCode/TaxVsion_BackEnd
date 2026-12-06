using System.Collections.Concurrent;
using System.Net;
using System.Net.Http.Json;
using System.Security.Claims;
using System.Text.Encodings.Web;
using System.Text.Json;
using BuildingBlocks.Authorization;
using BuildingBlocks.Infrastructure.Security;
using BuildingBlocks.Platform.Ops;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.Features;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using TaxVision.Gateway.PlatformSystem;
using Xunit;

namespace TaxVision.Gateway.Tests.PlatformSystem;

/// <summary>
/// <c>/platform/system/*</c> (V2-F8-L03): lecturas con <c>platform.system.health.read</c> preguntado a Auth (con caché
/// corta) o con token de servicio; reintento/descarte con <c>platform.operations.repair</c>, reautenticación y motivo.
/// Un servicio caído no tumba la respuesta. Auth y los servicios se simulan con handlers HTTP falsos.
/// </summary>
public sealed class PlatformSystemEndpointsTests
{
    private static readonly Guid Operator = Guid.Parse("1b6f3f0e-5d0a-4c55-9e43-5d2f6b7a0c01");

    [Fact]
    public async Task Require_permission_via_auth()
    {
        await using var app = await TestApp.StartAsync();
        app.Auth.Grant(Operator, PlatformPermissions.SystemHealthRead);

        var first = await app.Get("/platform/system/jobs", OperatorHeaders());
        var second = await app.Get("/platform/system/jobs", OperatorHeaders());

        Assert.Equal(HttpStatusCode.OK, first.StatusCode);
        Assert.Equal(HttpStatusCode.OK, second.StatusCode);
        // La segunda lectura sale de la caché corta (misma versión de permisos).
        Assert.Equal(1, app.Auth.Calls);
    }

    [Fact]
    public async Task An_operator_without_the_permission_is_rejected()
    {
        await using var app = await TestApp.StartAsync();
        app.Auth.Grant(Operator, PlatformPermissions.TenantsRead);

        var response = await app.Get("/platform/system/health", OperatorHeaders());

        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
        Assert.Equal("Platform.PermissionRequired", await ErrorCode(response));
    }

    [Fact]
    public async Task A_new_permissions_version_asks_auth_again()
    {
        await using var app = await TestApp.StartAsync();
        app.Auth.Grant(Operator, PlatformPermissions.SystemHealthRead);

        await app.Get("/platform/system/jobs", OperatorHeaders(permissionsVersion: 1));
        app.Auth.Grant(Operator);
        var after = await app.Get("/platform/system/jobs", OperatorHeaders(permissionsVersion: 2));

        Assert.Equal(HttpStatusCode.Forbidden, after.StatusCode);
        Assert.Equal(2, app.Auth.Calls);
    }

    [Fact]
    public async Task Auth_down_closes_with_503()
    {
        await using var app = await TestApp.StartAsync();
        app.Auth.Down = true;

        var response = await app.Get("/platform/system/jobs", OperatorHeaders());

        Assert.Equal(HttpStatusCode.ServiceUnavailable, response.StatusCode);
        Assert.Equal("Platform.PermissionCheckUnavailable", await ErrorCode(response));
    }

    [Theory]
    [InlineData("TenantAdmin")]
    [InlineData("TenantEmployee")]
    public async Task An_office_token_is_rejected_without_asking_auth(string actor)
    {
        await using var app = await TestApp.StartAsync();

        var response = await app.Get("/platform/system/messaging", new() { ["X-Test-Actor"] = actor });

        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
        Assert.Equal(0, app.Auth.Calls);
    }

    [Fact]
    public async Task Anonymous_is_rejected()
    {
        await using var app = await TestApp.StartAsync();

        var response = await app.Get("/platform/system/health", []);

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
    }

    [Fact]
    public async Task A_service_token_reads_without_asking_auth()
    {
        await using var app = await TestApp.StartAsync();

        var response = await app.Get("/platform/system/messaging", new() { ["X-Test-Actor"] = "Service" });

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal(0, app.Auth.Calls);
    }

    [Fact]
    public async Task Messaging_survives_a_service_that_is_down()
    {
        await using var app = await TestApp.StartAsync();
        app.Auth.Grant(Operator, PlatformPermissions.SystemHealthRead);

        var response = await app.Get("/platform/system/messaging", OperatorHeaders());
        var body = await response.Content.ReadFromJsonAsync<SystemMessagingResponse>(TestApp.Json);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var states = body!.Services.ToDictionary(s => s.Service, s => s.State);
        Assert.Equal(ServiceMessagingState.Ok, states["reminder"]);
        Assert.Equal(ServiceMessagingState.Unavailable, states["tasks"]);
        Assert.Equal(ServiceMessagingState.NotEnabled, states["notes"]);
        // Communication (Node) no tiene la pieza: no se consulta.
        Assert.DoesNotContain("communication", states.Keys);
        Assert.Equal(3, body.Services.Single(s => s.Service == "reminder").Status!.DeadLetters.Count);
        // El Gateway llama a los servicios con su token de servicio.
        Assert.All(app.Services.Requests, r => Assert.Equal("Bearer service-token", r.Authorization));
    }

    [Fact]
    public async Task Health_reports_each_service_including_the_unreachable()
    {
        await using var app = await TestApp.StartAsync();
        app.Auth.Grant(Operator, PlatformPermissions.SystemHealthRead);

        var response = await app.Get("/platform/system/health", OperatorHeaders());
        var body = await response.Content.ReadFromJsonAsync<SystemHealthResponse>(TestApp.Json);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var states = body!.Services.ToDictionary(s => s.Service, s => s.State);
        Assert.Equal(ServiceHealthState.Healthy, states["reminder"]);
        Assert.Equal(ServiceHealthState.Unreachable, states["tasks"]);
        Assert.Equal(ServiceHealthState.Unhealthy, states["notes"]);
        Assert.Equal(ServiceHealthState.Healthy, states["communication"]);
    }

    [Fact]
    public async Task Jobs_come_from_the_shared_store_and_a_store_failure_is_reported()
    {
        await using var app = await TestApp.StartAsync();
        app.Auth.Grant(Operator, PlatformPermissions.SystemHealthRead);
        var now = DateTimeOffset.UtcNow;
        app.Jobs.Items.Add(
            new JobRunSnapshot("reminder", "reminder-retention", now, now, 12, JobRunOutcome.Failed, "X", 3, null)
        );

        var ok = await (
            await app.Get("/platform/system/jobs", OperatorHeaders())
        ).Content.ReadFromJsonAsync<SystemJobsResponse>(TestApp.Json);
        app.Jobs.Broken = true;
        var broken = await (
            await app.Get("/platform/system/jobs", OperatorHeaders())
        ).Content.ReadFromJsonAsync<SystemJobsResponse>(TestApp.Json);

        Assert.True(ok!.Available);
        Assert.Equal(3, Assert.Single(ok.Jobs).ConsecutiveFailures);
        Assert.False(broken!.Available);
        Assert.Empty(broken.Jobs);
    }

    [Theory]
    [InlineData("replay")]
    [InlineData("discard")]
    public async Task Repair_forwards_the_operator_and_the_reason_to_the_owner_service(string action)
    {
        await using var app = await TestApp.StartAsync();
        app.Auth.Grant(Operator, PlatformPermissions.OperationsRepair);
        var id = Guid.NewGuid();

        var response = await app.Post(
            $"/platform/system/messaging/reminder/dead-letters/{id}/{action}",
            OperatorHeaders(reauthenticated: true),
            new { reason = "Broker was down; message is safe to resend." }
        );

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var forwarded = Assert.Single(app.Services.Requests, r => r.Method == "POST");
        Assert.Equal($"http://reminder.test/internal/ops/messaging/dead-letters/{id}/{action}", forwarded.Url);
        var request = JsonSerializer.Deserialize<DeadLetterActionRequest>(forwarded.Body!, TestApp.Json)!;
        Assert.Equal(Operator, request.OperatorUserId);
        Assert.Equal("Broker was down; message is safe to resend.", request.Reason);
        Assert.Contains(action, await response.Content.ReadAsStringAsync());
    }

    [Fact]
    public async Task Repair_requires_the_repair_permission()
    {
        await using var app = await TestApp.StartAsync();
        app.Auth.Grant(Operator, PlatformPermissions.SystemHealthRead);

        var response = await app.Post(
            $"/platform/system/messaging/reminder/dead-letters/{Guid.NewGuid()}/replay",
            OperatorHeaders(reauthenticated: true),
            new { reason = "Broker was down; message is safe to resend." }
        );

        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
        Assert.DoesNotContain(app.Services.Requests, r => r.Method == "POST");
    }

    [Fact]
    public async Task Repair_requires_a_recent_sign_in()
    {
        await using var app = await TestApp.StartAsync();
        app.Auth.Grant(Operator, PlatformPermissions.OperationsRepair);

        var response = await app.Post(
            $"/platform/system/messaging/reminder/dead-letters/{Guid.NewGuid()}/discard",
            OperatorHeaders(reauthenticated: false),
            new { reason = "Broker was down; message is safe to resend." }
        );

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
        Assert.Equal("Auth.ReauthenticationRequired", await ErrorCode(response));
        Assert.Contains("insufficient_user_authentication", response.Headers.WwwAuthenticate.ToString());
    }

    [Fact]
    public async Task Repair_rejects_a_short_reason_and_an_unknown_service()
    {
        await using var app = await TestApp.StartAsync();
        app.Auth.Grant(Operator, PlatformPermissions.OperationsRepair);

        var shortReason = await app.Post(
            $"/platform/system/messaging/reminder/dead-letters/{Guid.NewGuid()}/replay",
            OperatorHeaders(reauthenticated: true),
            new { reason = "short" }
        );
        var unknown = await app.Post(
            $"/platform/system/messaging/communication/dead-letters/{Guid.NewGuid()}/replay",
            OperatorHeaders(reauthenticated: true),
            new { reason = "Broker was down; message is safe to resend." }
        );

        Assert.Equal(HttpStatusCode.BadRequest, shortReason.StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, unknown.StatusCode);
        Assert.Equal("Platform.ServiceNotFound", await ErrorCode(unknown));
        Assert.DoesNotContain(app.Services.Requests, r => r.Method == "POST");
    }

    [Fact]
    public async Task Repair_passes_the_service_answer_through()
    {
        await using var app = await TestApp.StartAsync();
        app.Auth.Grant(Operator, PlatformPermissions.OperationsRepair);

        var response = await app.Post(
            $"/platform/system/messaging/reminder/dead-letters/{FakeServices.MissingDeadLetter}/replay",
            OperatorHeaders(reauthenticated: true),
            new { reason = "Broker was down; message is safe to resend." }
        );

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
        Assert.Equal("Platform.DeadLetterNotFound", await ErrorCode(response));
    }

    // V2-F9-L02: tabla BOLA/BFLA del Gateway. Cada ruta de /platform/system: operador sin permisos → 403, oficina →
    // 403, anónimo → 401, y el operador con el permiso de la ruta pasa la autorización.
    [Fact]
    public async Task Every_platform_system_route_denies_an_operator_without_its_permission()
    {
        await using var app = await TestApp.StartAsync();
        var routes = app.PlatformRoutes();
        Assert.Equal(5, routes.Count);

        var violations = new List<string>();
        foreach (var (method, url) in routes)
        {
            app.Auth.Grant(Operator);
            var without = await app.Send(method, url, OperatorHeaders(reauthenticated: true));
            var office = await app.Send(method, url, new() { ["X-Test-Actor"] = "TenantAdmin" });
            var anonymous = await app.Send(method, url, []);
            app.Auth.Grant(Operator, PlatformPermissions.SystemHealthRead, PlatformPermissions.OperationsRepair);
            var with = await app.Send(method, url, OperatorHeaders(permissionsVersion: 2, reauthenticated: true));

            if (without.StatusCode != HttpStatusCode.Forbidden)
                violations.Add($"{method} {url}: operador sin permiso → {(int)without.StatusCode}");
            if (office.StatusCode != HttpStatusCode.Forbidden)
                violations.Add($"{method} {url}: oficina → {(int)office.StatusCode}");
            if (anonymous.StatusCode != HttpStatusCode.Unauthorized)
                violations.Add($"{method} {url}: anónimo → {(int)anonymous.StatusCode}");
            if (with.StatusCode is HttpStatusCode.Forbidden or HttpStatusCode.Unauthorized)
                violations.Add($"{method} {url}: operador con permiso → {(int)with.StatusCode}");
        }

        Assert.Empty(violations);
    }

    private static Dictionary<string, string> OperatorHeaders(int permissionsVersion = 1, bool reauthenticated = false)
    {
        var headers = new Dictionary<string, string>
        {
            ["X-Test-Actor"] = "PlatformAdmin",
            ["X-Test-User"] = Operator.ToString(),
            ["X-Test-PermV"] = permissionsVersion.ToString(),
        };
        if (reauthenticated)
            headers["X-Test-Reauth"] = DateTimeOffset.UtcNow.AddMinutes(-2).ToUnixTimeSeconds().ToString();
        return headers;
    }

    private static async Task<string?> ErrorCode(HttpResponseMessage response)
    {
        using var json = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        return json.RootElement.TryGetProperty("code", out var code) ? code.GetString() : null;
    }

    private sealed class TestApp : IAsyncDisposable
    {
        public static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

        private readonly WebApplication _app;
        private readonly HttpClient _client;

        private TestApp(WebApplication app, HttpClient client, FakeAuth auth, FakeServices services, FakeJobs jobs)
        {
            _app = app;
            _client = client;
            Auth = auth;
            Services = services;
            Jobs = jobs;
        }

        public FakeAuth Auth { get; }
        public FakeServices Services { get; }
        public FakeJobs Jobs { get; }

        // Rutas propias del Gateway bajo /platform/system, descubiertas del host (no una lista a mano).
        public IReadOnlyList<(string Method, string Url)> PlatformRoutes() =>
            _app
                .Services.GetRequiredService<IEnumerable<EndpointDataSource>>()
                .SelectMany(s => s.Endpoints)
                .OfType<RouteEndpoint>()
                .Where(e => ("/" + e.RoutePattern.RawText!.TrimStart('/')).StartsWith(PlatformSystemEndpoints.Prefix))
                .SelectMany(e =>
                    (e.Metadata.GetMetadata<HttpMethodMetadata>()?.HttpMethods ?? ["GET"]).Select(m =>
                        (
                            m,
                            "/"
                                + e.RoutePattern.RawText!.TrimStart('/')
                                    .Replace("{service}", "reminder")
                                    .Replace("{id:guid}", Guid.NewGuid().ToString())
                        )
                    )
                )
                .ToList();

        public static async Task<TestApp> StartAsync()
        {
            var auth = new FakeAuth();
            var services = new FakeServices();
            var jobs = new FakeJobs();

            var builder = WebApplication.CreateBuilder(new WebApplicationOptions { EnvironmentName = "Testing" });
            builder.WebHost.UseUrls("http://127.0.0.1:0");
            builder.Logging.ClearProviders();
            builder.Configuration.AddInMemoryCollection(
                new Dictionary<string, string?>
                {
                    ["ReverseProxy:Clusters:auth:Destinations:d1:Address"] = "http://auth.test/",
                    ["ReverseProxy:Clusters:reminder:Destinations:d1:Address"] = "http://reminder.test/",
                    ["ReverseProxy:Clusters:tasks:Destinations:d1:Address"] = "http://tasks.test/",
                    ["ReverseProxy:Clusters:notes:Destinations:d1:Address"] = "http://notes.test",
                    ["ReverseProxy:Clusters:communication:Destinations:d1:Address"] = "http://communication.test/",
                    ["ConnectionStrings:Redis"] = "localhost:1",
                }
            );

            builder
                .Services.AddAuthentication(TestAuthHandler.Scheme)
                .AddScheme<AuthenticationSchemeOptions, TestAuthHandler>(TestAuthHandler.Scheme, _ => { });
            builder.Services.AddAuthorization();
            builder.Services.AddSingleton<IServiceTokenAcquirer, FakeTokens>();
            builder.Services.AddSingleton<IJobRunStore>(jobs);
            builder.Services.AddPlatformSystem(builder.Configuration);
            builder
                .Services.AddHttpClient(GatewayServiceTokenAcquirer.HttpClientName)
                .ConfigurePrimaryHttpMessageHandler(() => auth);
            builder
                .Services.AddHttpClient(PlatformServicesClient.HttpClientName)
                .ConfigurePrimaryHttpMessageHandler(() => services);

            var app = builder.Build();
            app.UseAuthentication();
            app.UseAuthorization();
            app.MapPlatformSystem();
            await app.StartAsync();

            var address = app
                .Services.GetRequiredService<IServer>()
                .Features.GetRequiredFeature<IServerAddressesFeature>()
                .Addresses.First();
            return new TestApp(app, new HttpClient { BaseAddress = new Uri(address) }, auth, services, jobs);
        }

        public Task<HttpResponseMessage> Send(string method, string path, Dictionary<string, string> headers) =>
            method == "GET"
                ? Get(path, headers)
                : Post(path, headers, new { reason = "Broker was down; message is safe to resend." });

        public Task<HttpResponseMessage> Get(string path, Dictionary<string, string> headers) =>
            Send(new HttpRequestMessage(HttpMethod.Get, path), headers);

        public Task<HttpResponseMessage> Post(string path, Dictionary<string, string> headers, object body) =>
            Send(new HttpRequestMessage(HttpMethod.Post, path) { Content = JsonContent.Create(body) }, headers);

        private Task<HttpResponseMessage> Send(HttpRequestMessage request, Dictionary<string, string> headers)
        {
            foreach (var (name, value) in headers)
                request.Headers.Add(name, value);
            return _client.SendAsync(request);
        }

        public async ValueTask DisposeAsync()
        {
            _client.Dispose();
            await _app.StopAsync();
            await _app.DisposeAsync();
        }
    }

    private sealed class TestAuthHandler(
        IOptionsMonitor<AuthenticationSchemeOptions> options,
        ILoggerFactory logger,
        UrlEncoder encoder
    ) : AuthenticationHandler<AuthenticationSchemeOptions>(options, logger, encoder)
    {
        public const string Scheme = "Test";

        protected override Task<AuthenticateResult> HandleAuthenticateAsync()
        {
            var headers = Request.Headers;
            if (!headers.TryGetValue("X-Test-Actor", out var actor))
                return Task.FromResult(AuthenticateResult.NoResult());

            var claims = new List<Claim> { new("actor_type", actor.ToString()) };
            if (headers.TryGetValue("X-Test-User", out var user))
                claims.Add(new Claim("sub", user.ToString()));
            if (headers.TryGetValue("X-Test-PermV", out var version))
                claims.Add(new Claim("perm_v", version.ToString()));
            if (headers.TryGetValue("X-Test-Reauth", out var reauth))
                claims.Add(new Claim("reauth_at", reauth.ToString()));

            var principal = new ClaimsPrincipal(new ClaimsIdentity(claims, Scheme));
            return Task.FromResult(AuthenticateResult.Success(new AuthenticationTicket(principal, Scheme)));
        }
    }

    private sealed class FakeTokens : IServiceTokenAcquirer
    {
        public Task<string?> GetTokenAsync(Guid tenantId, CancellationToken ct = default) =>
            Task.FromResult<string?>("service-token");
    }

    private sealed class FakeAuth : HttpMessageHandler
    {
        private readonly ConcurrentDictionary<Guid, string[]> _granted = new();
        private int _calls;

        public int Calls => _calls;
        public bool Down { get; set; }

        public void Grant(Guid user, params string[] permissions) => _granted[user] = permissions;

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            Interlocked.Increment(ref _calls);
            if (Down)
                throw new HttpRequestException("Auth is down.");

            var path = request.RequestUri!.AbsolutePath;
            var user = _granted.Keys.FirstOrDefault(id => path.Contains(id.ToString(), StringComparison.Ordinal));
            if (user == Guid.Empty || !path.EndsWith("/permissions-snapshot", StringComparison.Ordinal))
                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.NotFound));

            return Task.FromResult(
                new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = JsonContent.Create(
                        new
                        {
                            permissionsVersion = 1,
                            permissionCodes = _granted[user],
                            roleIds = Array.Empty<Guid>(),
                        }
                    ),
                }
            );
        }
    }

    private sealed record SeenRequest(string Method, string Url, string? Authorization, string? Body);

    private sealed class FakeServices : HttpMessageHandler
    {
        public static readonly Guid MissingDeadLetter = Guid.Parse("00000000-0000-0000-0000-00000000dead");

        public ConcurrentBag<SeenRequest> Requests { get; } = [];

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            var uri = request.RequestUri!;
            var body = request.Content is null ? null : await request.Content.ReadAsStringAsync(ct);
            if (!uri.AbsolutePath.StartsWith("/health", StringComparison.Ordinal))
                Requests.Add(
                    new SeenRequest(
                        request.Method.Method,
                        uri.ToString(),
                        request.Headers.Authorization?.ToString(),
                        body
                    )
                );

            if (uri.Host == "tasks.test")
                throw new HttpRequestException("Connection refused.");
            if (uri.AbsolutePath == "/health/ready")
                return new HttpResponseMessage(
                    uri.Host == "notes.test" ? HttpStatusCode.ServiceUnavailable : HttpStatusCode.OK
                );
            if (uri.Host == "notes.test")
                return new HttpResponseMessage(HttpStatusCode.NotFound);

            if (request.Method == HttpMethod.Post)
            {
                if (uri.AbsolutePath.Contains(MissingDeadLetter.ToString(), StringComparison.Ordinal))
                    return new HttpResponseMessage(HttpStatusCode.NotFound)
                    {
                        Content = JsonContent.Create(
                            new { code = "Platform.DeadLetterNotFound", message = "Not found." }
                        ),
                    };
                var action = uri.Segments[^1];
                return new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = JsonContent.Create(new DeadLetterActionResponse(Guid.NewGuid(), action, "Some.Message")),
                };
            }

            var status = new MessagingStatusResponse(
                "reminder",
                DateTimeOffset.UtcNow,
                new MessageQueueStatus(0, null),
                new MessageQueueStatus(0, null),
                0,
                new MessageQueueStatus(3, 120),
                [new DeadLetterTypeCount("Some.Message", "System.InvalidOperationException", 3, DateTimeOffset.UtcNow)],
                []
            );
            return new HttpResponseMessage(HttpStatusCode.OK) { Content = JsonContent.Create(status) };
        }
    }

    private sealed class FakeJobs : IJobRunStore
    {
        public List<JobRunSnapshot> Items { get; } = [];
        public bool Broken { get; set; }

        public Task<JobRunSnapshot?> GetAsync(string service, string job, CancellationToken ct) =>
            Task.FromResult(Items.FirstOrDefault(i => i.Service == service && i.Job == job));

        public Task SaveAsync(JobRunSnapshot snapshot, TimeSpan timeToLive, CancellationToken ct)
        {
            Items.Add(snapshot);
            return Task.CompletedTask;
        }

        public Task<IReadOnlyList<JobRunSnapshot>> ListAsync(CancellationToken ct) =>
            Broken
                ? throw new InvalidOperationException("Redis is down.")
                : Task.FromResult<IReadOnlyList<JobRunSnapshot>>(Items.ToList());
    }
}
