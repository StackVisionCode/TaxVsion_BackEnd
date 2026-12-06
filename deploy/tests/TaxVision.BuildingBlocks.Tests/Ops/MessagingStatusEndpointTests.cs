using System.Net;
using System.Net.Http.Json;
using System.Reflection;
using System.Security.Claims;
using System.Text.Encodings.Web;
using BuildingBlocks.Platform.Ops;
using BuildingBlocks.Results;
using BuildingBlocks.Web.Ops;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Xunit;

namespace TaxVision.BuildingBlocks.Tests.Ops;

/// <summary>
/// <c>internal/ops/messaging</c> y el reintento/descarte de la cola de errores solo aceptan token de servicio
/// (Kestrel en loopback con un esquema de prueba que arma las claims desde una cabecera).
/// </summary>
public sealed class MessagingStatusEndpointTests
{
    private static readonly Guid DeadLetterId = Guid.Parse("6f2b2f3e-0c51-4f0e-9e9a-6f1f1c1a0b01");

    [Fact]
    public async Task Requires_service_only()
    {
        await using var host = await Host.StartAsync();

        Assert.Equal(HttpStatusCode.Unauthorized, (await host.GetAsync(null)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await host.GetAsync("PlatformAdmin")).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await host.GetAsync("TenantAdmin")).StatusCode);

        var ok = await host.GetAsync("Service");
        Assert.Equal(HttpStatusCode.OK, ok.StatusCode);
        var body = await ok.Content.ReadFromJsonAsync<MessagingStatusResponse>();
        Assert.Equal("reminder", body!.Service);
        Assert.Equal(2, body.DeadLetters.Count);
    }

    [Theory]
    [InlineData("replay")]
    [InlineData("discard")]
    public async Task Dead_letter_actions_require_service_only(string action)
    {
        await using var host = await Host.StartAsync();

        var asOperator = await host.PostAsync("PlatformAdmin", action, DeadLetterId);
        var asService = await host.PostAsync("Service", action, DeadLetterId);
        var missing = await host.PostAsync("Service", action, Guid.NewGuid());

        Assert.Equal(HttpStatusCode.Forbidden, asOperator.StatusCode);
        Assert.Equal(HttpStatusCode.OK, asService.StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, missing.StatusCode);
        Assert.Equal([$"{action}:{DeadLetterId}"], host.Operator.Calls);
    }

    // Solo metadatos: ningún DTO de la pieza lleva cuerpo, texto de excepción, contenido ni datos personales.
    [Fact]
    public void Messaging_and_job_dtos_carry_only_metadata()
    {
        string[] forbidden = ["body", "payload", "content", "exceptionmessage", "email", "phone", "address", "token"];
        var dtos = new[]
        {
            typeof(MessagingStatusResponse),
            typeof(MessageQueueStatus),
            typeof(DeadLetterTypeCount),
            typeof(DeadLetterEntry),
            typeof(DeadLetterActionResponse),
            typeof(JobRunSnapshot),
        };

        var leaks = dtos.SelectMany(t => t.GetProperties(BindingFlags.Public | BindingFlags.Instance))
            .Select(p => $"{p.DeclaringType!.Name}.{p.Name}")
            .Where(name => forbidden.Any(f => name.ToLowerInvariant().Contains(f)))
            .ToList();

        Assert.Empty(leaks);
    }

    private sealed class Host : IAsyncDisposable
    {
        private readonly WebApplication _app;
        private readonly HttpClient _client;

        private Host(WebApplication app, HttpClient client, FakeOperator op)
        {
            _app = app;
            _client = client;
            Operator = op;
        }

        public FakeOperator Operator { get; }

        public static async Task<Host> StartAsync()
        {
            var builder = WebApplication.CreateBuilder();
            builder.Logging.ClearProviders();
            builder.WebHost.UseUrls("http://127.0.0.1:0");
            builder
                .Services.AddAuthentication(HeaderAuthenticationHandler.Scheme)
                .AddScheme<AuthenticationSchemeOptions, HeaderAuthenticationHandler>(
                    HeaderAuthenticationHandler.Scheme,
                    _ => { }
                );
            builder.Services.AddAuthorization();
            var op = new FakeOperator();
            builder.Services.AddSingleton<IMessagingStatusReader, FakeReader>();
            builder.Services.AddSingleton<IDeadLetterOperator>(op);

            var app = builder.Build();
            app.UseAuthentication();
            app.UseAuthorization();
            app.MapPlatformOps();
            await app.StartAsync();

            var address = app
                .Services.GetRequiredService<IServer>()
                .Features.Get<IServerAddressesFeature>()!
                .Addresses.First();
            return new Host(app, new HttpClient { BaseAddress = new Uri(address) }, op);
        }

        public Task<HttpResponseMessage> GetAsync(string? actor) =>
            _client.SendAsync(Request(HttpMethod.Get, "/internal/ops/messaging", actor));

        public Task<HttpResponseMessage> PostAsync(string actor, string action, Guid id)
        {
            var request = Request(HttpMethod.Post, $"/internal/ops/messaging/dead-letters/{id}/{action}", actor);
            request.Content = JsonContent.Create(
                new DeadLetterActionRequest("Replaying after the broker outage", Guid.NewGuid())
            );
            return _client.SendAsync(request);
        }

        private static HttpRequestMessage Request(HttpMethod method, string path, string? actor)
        {
            var request = new HttpRequestMessage(method, path);
            if (actor is not null)
                request.Headers.Add(HeaderAuthenticationHandler.Header, actor);
            return request;
        }

        public async ValueTask DisposeAsync()
        {
            _client.Dispose();
            await _app.StopAsync();
            await _app.DisposeAsync();
        }
    }

    private sealed class FakeReader : IMessagingStatusReader
    {
        public Task<MessagingStatusResponse> ReadAsync(CancellationToken ct = default) =>
            Task.FromResult(
                new MessagingStatusResponse(
                    "reminder",
                    DateTimeOffset.UtcNow,
                    new MessageQueueStatus(1, 30),
                    new MessageQueueStatus(0, null),
                    0,
                    new MessageQueueStatus(2, 600),
                    [],
                    []
                )
            );
    }

    internal sealed class FakeOperator : IDeadLetterOperator
    {
        public List<string> Calls { get; } = [];

        public Task<Result<DeadLetterActionResponse>> ReplayAsync(
            Guid id,
            DeadLetterActionRequest request,
            CancellationToken ct = default
        ) => Act("replay", id);

        public Task<Result<DeadLetterActionResponse>> DiscardAsync(
            Guid id,
            DeadLetterActionRequest request,
            CancellationToken ct = default
        ) => Act("discard", id);

        private Task<Result<DeadLetterActionResponse>> Act(string action, Guid id)
        {
            if (id != DeadLetterId)
                return Task.FromResult(Result.Failure<DeadLetterActionResponse>(PlatformOpsErrors.DeadLetterNotFound));
            Calls.Add($"{action}:{id}");
            return Task.FromResult(Result.Success(new DeadLetterActionResponse(id, action, "SomeMessage")));
        }
    }

    private sealed class HeaderAuthenticationHandler(
        IOptionsMonitor<AuthenticationSchemeOptions> options,
        ILoggerFactory logger,
        UrlEncoder encoder
    ) : AuthenticationHandler<AuthenticationSchemeOptions>(options, logger, encoder)
    {
        public const string Scheme = "Test";
        public const string Header = "X-Test-Actor";

        protected override Task<AuthenticateResult> HandleAuthenticateAsync()
        {
            if (!Request.Headers.TryGetValue(Header, out var actor))
                return Task.FromResult(AuthenticateResult.NoResult());
            var identity = new ClaimsIdentity([new Claim("actor_type", actor.ToString())], Scheme);
            return Task.FromResult(
                AuthenticateResult.Success(new AuthenticationTicket(new ClaimsPrincipal(identity), Scheme))
            );
        }
    }
}
